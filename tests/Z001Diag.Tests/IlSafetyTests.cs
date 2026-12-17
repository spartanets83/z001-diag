using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace Z001Diag.Tests;

public sealed class IlSafetyTests
{
    private static readonly Dictionary<ushort, OpCode> Codes = typeof(OpCodes)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(field => (OpCode)field.GetValue(null)!)
        .ToDictionary(op => unchecked((ushort)op.Value));

    // Reading directly from Socket lets us exclude NetworkStream even through Stream aliases.
    private static readonly string[] Forbidden = ["TcpClient", "UdpClient", "SslStream", "ClientWebSocket",
        "HttpClient", "WebClient", "SocketTaskExtensions", "NetworkStream"];

    private static IEnumerable<string> Violations(MetadataReader metadata) =>
        metadata.TypeReferences.Select(h => metadata.GetString(metadata.GetTypeReference(h).Name)).Intersect(Forbidden);

    private static void NegativeFixture() => GC.KeepAlive(Array.Empty<System.Net.Sockets.TcpClient>());

    [Fact]
    public void GenericAndStreamBypassesDetected()
    {
        using var file = File.OpenRead(typeof(IlSafetyTests).Assembly.Location);
        using var pe = new PEReader(file);
        var metadata = pe.GetMetadataReader();
        Assert.Contains("TcpClient", Violations(metadata));
        Assert.Contains("NetworkStream", Violations(metadata));
        var method = metadata.GetMethodDefinition(metadata.MethodDefinitions.Single(h =>
            metadata.GetString(metadata.GetMethodDefinition(h).Name) == nameof(NegativeFixture)));
        Assert.Contains(("Array", "Empty"), Calls(pe.GetMethodBody(method.RelativeVirtualAddress), metadata));
    }

    [Theory]
    [InlineData("Debug")]
    [InlineData("Release")]
    public void SocketWritesAreConfinedToGuardedSend(string configuration)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "Z001Diag.slnx")))
            root = root.Parent;
        Assert.NotNull(root);
        int sockets = 0;
        foreach (var project in Directory.GetDirectories(Path.Combine(root.FullName, "src"), "Z001Diag.*"))
        {
            string assembly = Path.Combine(project, "bin", configuration, "net10.0", Path.GetFileName(project) + ".dll");
            using var stream = File.OpenRead(assembly);
            using var pe = new PEReader(stream);
            var metadata = pe.GetMetadataReader();
            Assert.Empty(Violations(metadata));
            Assert.DoesNotContain(metadata.AssemblyReferences,h=>
                metadata.GetString(metadata.GetAssemblyReference(h).Name)=="Z001Diag.Tests");
            foreach(var definition in metadata.TypeDefinitions)
            {
                var candidate=metadata.GetTypeDefinition(definition);
                foreach(var implementation in candidate.GetInterfaceImplementations())
                {
                    var contract=metadata.GetInterfaceImplementation(implementation).Interface;
                    var contractName=contract.Kind switch
                    {
                        HandleKind.TypeDefinition=>metadata.GetString(metadata.GetTypeDefinition((TypeDefinitionHandle)contract).Name),
                        HandleKind.TypeReference=>metadata.GetString(metadata.GetTypeReference((TypeReferenceHandle)contract).Name),
                        _=>""
                    };
                    if (contractName!="ISelectedAdapter") continue;
                    Assert.Equal("Z001Diag.Protocols",Path.GetFileName(project));
                    Assert.Equal("SelectedAdapter",metadata.GetString(candidate.Name));
                }
            }
            foreach (var handle in metadata.MethodDefinitions)
            {
                var method = metadata.GetMethodDefinition(handle);
                if (method.RelativeVirtualAddress == 0) continue;
                var type = metadata.GetTypeDefinition(method.GetDeclaringType());
                string name = metadata.GetString(type.Name);
                bool guarded = false;
                foreach (var (owner, member) in Calls(pe.GetMethodBody(method.RelativeVirtualAddress), metadata))
                {
                    Assert.False(owner is "FieldInfo" or "FieldInfoExtensions" && member.StartsWith("SetValue", StringComparison.Ordinal));
                    Assert.NotEqual("TestTransport",member);
                    if(owner=="ProcessStartInfo" || owner=="Process" && member is "Start" or "set_StartInfo")
                    {
                        var outer=type.GetDeclaringType();
                        Assert.False(outer.IsNil);
                        string parent=metadata.GetString(metadata.GetTypeDefinition(outer).Name);
                        Assert.True((Path.GetFileName(project),parent) switch
                        {
                            ("Z001Diag.Cli","Commands")=>name.StartsWith("<Simulator>",StringComparison.Ordinal),
                            ("Z001Diag.Adb","AdbClient")=>name.StartsWith("<Execute>",StringComparison.Ordinal),
                            _=>false
                        },$"{name}: {owner}.{member}");
                    }
                    if (owner=="Discovery" && member==".ctor" && !project.EndsWith(".Cli",StringComparison.Ordinal)) Assert.Equal("Connection",name);
                    if (owner == "ReadOnlyGuard" && member == "Validate") guarded = true;
                    if (!(owner switch
                    {
                        "Socket" => member.Contains("Send", StringComparison.Ordinal),
                        "NetworkStream" => member.Contains("Write", StringComparison.Ordinal),
                        "HttpClient" or "WebClient" => true,
                        _ => false
                    })) continue;
                    Assert.Equal("Z001Diag.Protocols", Path.GetFileName(project));
                    Assert.StartsWith("<SendAsync>", name, StringComparison.Ordinal);
                    Assert.Equal("GuardedSocket", metadata.GetString(metadata.GetTypeDefinition(type.GetDeclaringType()).Name));
                    Assert.True(guarded, $"Missing guard before {owner}.{member}");
                    sockets++;
                }
            }
        }
        Assert.True(sockets >= 2);
    }

    private static IEnumerable<(string Owner, string Member)> Calls(MethodBodyBlock body, MetadataReader metadata)
    {
        var reader = body.GetILReader();
        while (reader.RemainingBytes > 0)
        {
            ushort code = reader.ReadByte();
            if (code == 0xfe) code = (ushort)(0xfe00 + reader.ReadByte());
            var op = Codes[code];
            if (op.OperandType == OperandType.InlineMethod)
            {
                var handle = MetadataTokens.EntityHandle(reader.ReadInt32());
                if (handle.Kind == HandleKind.MethodSpecification)
                    handle = metadata.GetMethodSpecification((MethodSpecificationHandle)handle).Method;
                if (handle.Kind == HandleKind.MemberReference)
                {
                    var reference = metadata.GetMemberReference((MemberReferenceHandle)handle);
                    if (reference.Parent.Kind == HandleKind.TypeReference)
                        yield return (metadata.GetString(metadata.GetTypeReference((TypeReferenceHandle)reference.Parent).Name),
                            metadata.GetString(reference.Name));
                }
                else if (handle.Kind == HandleKind.MethodDefinition)
                {
                    var method = metadata.GetMethodDefinition((MethodDefinitionHandle)handle);
                    yield return (metadata.GetString(metadata.GetTypeDefinition(method.GetDeclaringType()).Name),
                        metadata.GetString(method.Name));
                }
                continue;
            }
            int size = op.OperandType switch
            {
                OperandType.InlineNone => 0,
                OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                OperandType.InlineVar => 2,
                OperandType.InlineI8 or OperandType.InlineR => 8,
                OperandType.InlineSwitch => checked(reader.ReadInt32() * 4),
                _ => 4
            };
            reader.Offset = checked(reader.Offset + size);
        }
    }
}
