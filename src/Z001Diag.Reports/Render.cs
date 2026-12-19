using System.Net;
using System.Text;
using PdfSharp.Drawing;
using PdfSharp.Fonts;
using PdfSharp.Pdf;

namespace Z001Diag.Reports;

public sealed partial class Report
{
    public string Html()
    {
        static string E(string s)=>WebUtility.HtmlEncode(s);
        var html=new StringBuilder("<!doctype html><html lang=\"").Append(russian?"ru":"en").Append("\"><meta charset=utf-8>")
            .Append("<meta name=viewport content=\"width=device-width,initial-scale=1\"><title>").Append(T(titleKey)).Append("</title>");
        html.Append("""
            <style>
            *{box-sizing:border-box}body{margin:0 auto;padding:4vw;max-width:1080px;background:#f4f7f8;color:#193447;font:15px/1.55 system-ui,sans-serif}
            header{background:#123244;color:white;padding:2em;border-radius:14px}header b{color:#80e1cc;letter-spacing:.16em}
            h1{font-size:2.1em;line-height:1.2;margin:.5em 0}h2{color:#086961;font-size:1.28em;break-after:avoid}
            section{border-radius:12px;background:white;padding:1em 2em;margin:1.3em 0}table{width:100%;border-collapse:collapse;table-layout:fixed}
            tr{break-inside:avoid;border-top:1px solid #dbe4e7}th,td{text-align:left;vertical-align:top;padding:.6em;overflow-wrap:anywhere;white-space:pre-wrap}
            th{width:30%;font-weight:600}td{font-variant-numeric:tabular-nums}.warn{color:#8a410a;background:#fff4df}
            @media(max-width:620px){body{font-size:13px}section,header{padding:1em}th{width:36%}}
            @media print{body{background:white;padding:0;font-size:10pt}header{background:white;color:#123244}section{padding:0}}
            </style><body><header><b>Z001 / DIAG</b><h1>
            """).Append(T(titleKey)).Append("</h1>").Append(E(subtitle)).Append("</header>");
        foreach(var section in sections)
        {
            html.Append("<section><h2>").Append(E(section.Name)).Append("</h2><table>");
            foreach(var line in section.Lines)
                html.Append(line.Warning?"<tr class=warn>":"<tr>").Append("<th scope=row>").Append(E(line.Label))
                    .Append("</th><td>").Append(E(line.Content)).Append("</td></tr>");
            html.Append("</table></section>");
        }
        return html.Append("</body></html>").ToString();
    }

    private sealed class Fonts:IFontResolver
    {
        public FontResolverInfo ResolveTypeface(string familyName,bool bold,bool italic)=>new(bold?"Bold":"Regular");
        public byte[] GetFont(string faceName)
        {
            using var stream=typeof(Report).Assembly.GetManifestResourceStream($"Z001Diag.Reports.Fonts.Inter-{faceName}.ttf")!;
            using var bytes=new MemoryStream();
            stream.CopyTo(bytes);
            return bytes.ToArray();
        }
    }
    private static readonly object Sync=new();
    public void Pdf(Stream destination)
    {
        lock(Sync)
        {
            GlobalFontSettings.FontResolver??=new Fonts();
            Draw(destination);
        }
    }

    private void Draw(Stream destination)
    {
        using var document=new PdfDocument();
        document.Info.Title=T(titleKey);
        document.Info.Author="Z001 Diag";
        document.Info.Keywords="";
        document.Info.Subject="";
        XFont Font(double size,bool bold=false)=>new("Inter",size,bold?XFontStyleEx.Bold:XFontStyleEx.Regular);
        var normal=Font(9);
        var strong=Font(9,true);
        var title=Font(22,true);
        var heading=Font(14,true);
        XBrush Color(int r,int g,int b)=>new XSolidBrush(XColor.FromArgb(r,g,b));
        var ink=Color(21,49,68);
        var accent=Color(0,104,93);
        var caution=Color(151,68,10);
        var linePen=new XPen(XColor.FromArgb(214,225,231),.5);
        XGraphics? graphics=null;
        double y=0;
        void Page()
        {
            graphics?.Dispose();
            var page=document.AddPage();
            page.Size=PdfSharp.PageSize.A4;
            graphics=XGraphics.FromPdfPage(page);
            graphics.DrawString("Z001   /   DIAG",strong,accent,36,36);
            graphics.DrawString($"{document.PageCount:00}",strong,ink,537,36);
            graphics.DrawLine(linePen,36,46,559,46);
            graphics.DrawString(subtitle,normal,ink,36,815);
            y=66;
        }
        IEnumerable<string> Wrap(string value,XFont font,double width)
        {
            foreach(string paragraph in value.Replace("\r","").Replace('\t',' ').Split('\n'))
            {
                string buffer="";
                foreach(var rune in paragraph.EnumerateRunes())
                {
                    string next=rune.Value<32?" ":rune.ToString();
                    if(graphics!.MeasureString(buffer+next,font).Width>width)
                    {
                        int cut=buffer.LastIndexOf(' ');
                        if(cut<buffer.Length/2)cut=buffer.Length;
                        yield return buffer[..cut];
                        buffer=buffer[cut..].TrimStart();
                    }
                    buffer+=next;
                }
                yield return buffer;
            }
        }
        Page();
        try
        {
            graphics!.DrawString(T(titleKey),title,ink,36,79);
            graphics.DrawString(subtitle,normal,accent,36,101);
            y=116;
            foreach(var section in sections)
            {
                if(y>735)Page();
                y+=18;
                graphics!.DrawString(section.Name,heading,accent,36,y);
                y+=13;
                foreach(var row in section.Lines)
                {
                    var left=Wrap(row.Label,strong,143).ToArray();
                    var right=Wrap(row.Content,normal,365).ToArray();
                    int height=Math.Max(left.Length,right.Length);
                    if(y+height*13+7>791 && height<50)Page();
                    graphics!.DrawLine(linePen,36,y,559,y);
                    y+=3;
                    for(int i=0;i<height;i++)
                    {
                        if(y>775)Page();
                        y+=13;
                        var brush=row.Warning?caution:ink;
                        if(i<left.Length)graphics!.DrawString(left[i],strong,brush,36,y);
                        if(i<right.Length)graphics!.DrawString(right[i],normal,brush,193,y);
                    }
                    y+=5;
                }
            }
        }
        finally {graphics?.Dispose();}
        document.Save(destination,false);
    }
}
