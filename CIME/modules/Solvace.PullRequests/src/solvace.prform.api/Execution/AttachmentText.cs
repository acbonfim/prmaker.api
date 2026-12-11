using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace solvace.prform.Execution;

/// <summary>
/// Como o anexo de um card volta para o modelo: imagem, texto, Office (Word/Excel/PowerPoint viram texto aqui) ou binário
/// (PDF, vídeo, áudio, zip — vão para o leitor de evidências). Antes o .docx caía como texto (o tipo tem "xml" no nome) e o
/// modelo recebia os bytes do zip.
/// </summary>
public static partial class AttachmentText
{
    public enum Kind { Image, Text, Office, Binary }

    public static Kind Classify(string contentType, string? name, byte[] data)
    {
        var type = contentType.ToLowerInvariant();
        var ext = Path.GetExtension(name ?? string.Empty).ToLowerInvariant();
        if (type.StartsWith("image/") && !type.Contains("svg")) return Kind.Image;
        if (ext is ".docx" or ".xlsx" or ".pptx" || type.Contains("officedocument")) return Kind.Office;
        if (StartsWith(data, "PK\u0003\u0004"u8) || StartsWith(data, "%PDF"u8) || StartsWith(data, [0xD0, 0xCF, 0x11, 0xE0]))
            return Kind.Binary;
        if (type.StartsWith("video/") || type.StartsWith("audio/") || type.Contains("pdf") || type.Contains("zip")
            || type.Contains("msword") || type.Contains("ms-excel") || type.Contains("ms-powerpoint") || type.Contains("octet-stream") && data.Length == 0)
            return Kind.Binary;
        if (type.StartsWith("text/") || type.Contains("json") || type.Contains("xml") || type.Contains("csv")) return Kind.Text;
        return data.Length < 2_000_000 && !data.Take(4096).Contains((byte)0) ? Kind.Text : Kind.Binary;
    }

    /// <summary>Texto de um .docx/.xlsx/.pptx (parágrafos, tabelas como linhas "a | b", planilhas e slides); null se não abrir.</summary>
    public static string? Office(byte[] data, string? name)
    {
        try
        {
            using var zip = new ZipArchive(new MemoryStream(data), ZipArchiveMode.Read);
            var ext = Path.GetExtension(name ?? string.Empty).ToLowerInvariant();
            if (ext == ".docx" || zip.GetEntry("word/document.xml") is not null) return Docx(zip);
            if (ext == ".xlsx" || zip.GetEntry("xl/workbook.xml") is not null) return Xlsx(zip);
            if (ext == ".pptx" || zip.GetEntry("ppt/presentation.xml") is not null) return Pptx(zip);
            return null;
        }
        catch (Exception e) when (e is InvalidDataException or System.Xml.XmlException or IOException)
        {
            return null;
        }
    }

    private static XNamespace W => "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static XNamespace A => "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static XNamespace S => "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static XNamespace R => "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static XNamespace Rel => "http://schemas.openxmlformats.org/package/2006/relationships";

    private static string? Docx(ZipArchive zip)
    {
        var body = Load(zip, "word/document.xml")?.Root?.Element(W + "body");
        if (body is null) return null;
        var sb = new StringBuilder();
        foreach (var block in body.Elements())
        {
            if (block.Name == W + "p") Line(sb, Paragraph(block));
            else if (block.Name == W + "tbl")
                foreach (var row in block.Descendants(W + "tr"))
                    Line(sb, "| " + string.Join(" | ", row.Elements(W + "tc").Select(c =>
                        string.Join(" ", c.Descendants(W + "p").Select(Paragraph).Where(t => t.Length > 0)))) + " |");
        }
        return sb.ToString().TrimEnd();
    }

    private static string Paragraph(XElement p)
    {
        var sb = new StringBuilder();
        foreach (var e in p.Descendants())
        {
            if (e.Name == W + "t") sb.Append(e.Value);
            else if (e.Name == W + "tab") sb.Append('\t');
            else if (e.Name == W + "br") sb.Append('\n');
        }
        return sb.ToString().Trim();
    }

    private static string? Pptx(ZipArchive zip)
    {
        var slides = zip.Entries.Select(e => (e, m: SlideName().Match(e.FullName))).Where(x => x.m.Success)
            .OrderBy(x => int.Parse(x.m.Groups[1].Value)).ToList();
        if (slides.Count == 0) return null;
        var sb = new StringBuilder();
        foreach (var (entry, m) in slides)
        {
            sb.Append("=== slide ").Append(m.Groups[1].Value).Append('\n');
            using var s = entry.Open();
            foreach (var p in XDocument.Load(s).Descendants(A + "p"))
                Line(sb, string.Concat(p.Descendants(A + "t").Select(t => t.Value)).Trim());
        }
        return sb.ToString().TrimEnd();
    }

    private const int MaxRows = 400;

    private static string? Xlsx(ZipArchive zip)
    {
        var book = Load(zip, "xl/workbook.xml")?.Root;
        if (book is null) return null;
        var shared = Load(zip, "xl/sharedStrings.xml")?.Root?.Elements(S + "si")
            .Select(si => string.Concat(si.Descendants(S + "t").Select(t => t.Value))).ToList() ?? [];
        var targets = Load(zip, "xl/_rels/workbook.xml.rels")?.Root?.Elements(Rel + "Relationship")
            .ToDictionary(r => (string?)r.Attribute("Id") ?? "", r => (string?)r.Attribute("Target") ?? "") ?? [];
        var sb = new StringBuilder();
        foreach (var sheet in book.Descendants(S + "sheet"))
        {
            sb.Append("=== planilha: ").Append((string?)sheet.Attribute("name")).Append('\n');
            var target = targets.GetValueOrDefault((string?)sheet.Attribute(R + "id") ?? "", "").TrimStart('/');
            if (!target.StartsWith("xl/")) target = "xl/" + target;
            var rows = Load(zip, target)?.Descendants(S + "row").ToList() ?? [];
            foreach (var row in rows.Take(MaxRows))
            {
                var cells = row.Elements(S + "c").Select(c =>
                {
                    var v = c.Element(S + "v")?.Value;
                    return (string?)c.Attribute("t") switch
                    {
                        "s" when int.TryParse(v, out var i) && i < shared.Count => shared[i],
                        "inlineStr" => string.Concat(c.Descendants(S + "t").Select(t => t.Value)),
                        _ => v ?? ""
                    };
                }).ToList();
                if (cells.Any(c => c.Length > 0)) Line(sb, string.Join(" | ", cells));
            }
            if (rows.Count > MaxRows) Line(sb, $"... (mais {rows.Count - MaxRows} linhas — corte em {MaxRows})");
        }
        return sb.ToString().TrimEnd();
    }

    private static XDocument? Load(ZipArchive zip, string path)
    {
        var entry = zip.GetEntry(path);
        if (entry is null) return null;
        using var s = entry.Open();
        return XDocument.Load(s);
    }

    private static void Line(StringBuilder sb, string text)
    {
        if (text.Length > 0) sb.Append(text).Append('\n');
    }

    private static bool StartsWith(byte[] data, ReadOnlySpan<byte> magic) => data.AsSpan().StartsWith(magic);

    [GeneratedRegex(@"^ppt/slides/slide(\d+)\.xml$")]
    private static partial Regex SlideName();
}
