using Z001Diag.Core;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Z001Diag.App;
using Z001Diag.Protocols;

namespace Z001Diag.Tests;

public class GuideTests
{
    private sealed class Offline:ICards
    {
        public IEnumerable<Card> Enumerate()=>[];
    }
    [AvaloniaFact]
    public void E26Guide()
    {
        var root=Directory.CreateTempSubdirectory();
        try
        {
            var vm=new Workspace(new(root.FullName,root.FullName,true));
            var window=new Shell(vm,new Offline(),false);
            window.Show();
            vm.AcceptCommand.Execute(null);
            foreach(bool ru in new[]{true,false})
            foreach(int theme in new[]{1,2})
            foreach(int width in new[]{1280,1920})
            {
                vm.Settings.Theme=theme;
                vm.Settings.Russian=ru;
                window.Width=width;
                window.Height=width==1280?720:1080;
                vm.Save();
                window.Navigate(13);
                window.UpdateLayout();
                var labels=window.GetVisualDescendants().OfType<TextBlock>().Select(x=>x.Text).ToList();
                foreach(var word in new[]{"169.254.10.10","SmartScreen","Peripheral","SOH",ru?"Приёмщику":"reviewer"})
                    Assert.Contains(labels,s=>s?.Contains(word,StringComparison.Ordinal)==true);
                using var frame=window.CaptureRenderedFrame();
                Assert.Equal(width,frame!.PixelSize.Width);
                if(Environment.GetEnvironmentVariable("Z001_SCREENSHOTS") is string path)
                    frame.Save(Path.Combine(Directory.CreateDirectory(path).FullName,
                        $"help-{(ru?"ru":"en")}-{(theme==1?"light":"dark")}-{width}.png"),
                        Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            }
            window.Close();
        }
        finally {root.Delete(true);}
    }
}
