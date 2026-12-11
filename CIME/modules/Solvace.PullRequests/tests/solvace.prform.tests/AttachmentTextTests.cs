using System.IO.Compression;
using System.Text;
using solvace.prform.Execution;
using Xunit;

namespace solvace.prform.tests;

/// <summary>
/// Anexo do card para o modelo: o .docx caía como texto (o tipo "openxmlformats…" tem "xml") e voltavam os bytes do zip —
/// o especialista da gestão concluiu que não dava para ler. Office vira texto; PDF/zip/vídeo vão ao leitor de evidências.
/// </summary>
public class AttachmentTextTests
{
    private const string Docx = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
    private const string W = "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"";

    private static byte[] Zip(params (string Path, string Xml)[] entries)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
            foreach (var (path, xml) in entries)
            {
                using var s = zip.CreateEntry(path).Open();
                s.Write(Encoding.UTF8.GetBytes(xml));
            }
        return ms.ToArray();
    }

    [Fact]
    public void Word_is_office_and_comes_back_as_text_with_tables()
    {
        var data = Zip(("word/document.xml",
            $"<w:document {W}><w:body>" +
            "<w:p><w:r><w:t>Relato do cliente</w:t></w:r></w:p>" +
            "<w:p><w:r><w:t xml:space=\"preserve\">Erro ao </w:t></w:r><w:r><w:t>salvar</w:t></w:r></w:p>" +
            "<w:tbl><w:tr><w:tc><w:p><w:r><w:t>Tela</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>Ordens</w:t></w:r></w:p></w:tc></w:tr></w:tbl>" +
            "</w:body></w:document>"));

        Assert.Equal(AttachmentText.Kind.Office, AttachmentText.Classify(Docx, "relato.docx", data));
        Assert.Equal("Relato do cliente\nErro ao salvar\n| Tela | Ordens |", AttachmentText.Office(data, "relato.docx"));
    }

    [Fact]
    public void Excel_and_powerpoint_become_text()
    {
        var xlsx = Zip(
            ("xl/workbook.xml", "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" " +
                                "xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets>" +
                                "<sheet name=\"Dados\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>"),
            ("xl/_rels/workbook.xml.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                                           "<Relationship Id=\"rId1\" Target=\"worksheets/sheet1.xml\"/></Relationships>"),
            ("xl/sharedStrings.xml", "<sst xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><si><t>Planta</t></si></sst>"),
            ("xl/worksheets/sheet1.xml", "<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData>" +
                                         "<row><c t=\"s\"><v>0</v></c><c><v>42</v></c></row></sheetData></worksheet>"));
        var pptx = Zip(
            ("ppt/presentation.xml", "<p/>"),
            ("ppt/slides/slide2.xml", "<s xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\"><a:p><a:r><a:t>Depois</a:t></a:r></a:p></s>"),
            ("ppt/slides/slide1.xml", "<s xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\"><a:p><a:r><a:t>Antes</a:t></a:r></a:p></s>"));

        Assert.Equal("=== planilha: Dados\nPlanta | 42", AttachmentText.Office(xlsx, "dados.xlsx"));
        Assert.Equal("=== slide 1\nAntes\n=== slide 2\nDepois", AttachmentText.Office(pptx, "apresentacao.pptx"));
    }

    [Fact]
    public void Pdf_zip_and_video_go_to_the_reader_text_and_images_stay()
    {
        var zip = Zip(("a.txt", "x"));
        Assert.Equal(AttachmentText.Kind.Binary, AttachmentText.Classify("application/pdf", "laudo.pdf", "%PDF-1.7\n..."u8.ToArray()));
        Assert.Equal(AttachmentText.Kind.Binary, AttachmentText.Classify("application/octet-stream", "logs.zip", zip));
        Assert.Equal(AttachmentText.Kind.Binary, AttachmentText.Classify("application/xml", "disfarcado.xml", zip));
        Assert.Equal(AttachmentText.Kind.Binary, AttachmentText.Classify("video/mp4", "tela.mp4", [0, 0, 0, 24]));
        Assert.Equal(AttachmentText.Kind.Text, AttachmentText.Classify("application/xml", "config.xml", "<a>1</a>"u8.ToArray()));
        Assert.Equal(AttachmentText.Kind.Text, AttachmentText.Classify("application/octet-stream", "erro.log", "linha 1\nlinha 2"u8.ToArray()));
        Assert.Equal(AttachmentText.Kind.Image, AttachmentText.Classify("image/png", "print.png", [0x89, 0x50]));
        Assert.Null(AttachmentText.Office("nao e zip"u8.ToArray(), "quebrado.docx"));
    }
}
