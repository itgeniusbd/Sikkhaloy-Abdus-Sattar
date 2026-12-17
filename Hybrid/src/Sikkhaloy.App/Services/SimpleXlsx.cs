using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

namespace Sikkhaloy.App.Services;

/// <summary>
/// Minimal .xlsx (Office Open XML) writer and reader built on ZipArchive + XML only, so it runs the same in
/// Sikkhaloy.Web (server) and Sikkhaloy.Client (desktop WebView) without any Excel package. Used by the bulk admission
/// sample file (styled headers, text-formatted columns, drop-down lists) and by the upload parser.
/// </summary>
public static class SimpleXlsx
{
    public const string Mime = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    // cellXfs indexes in styles.xml (keep in the same order as StylesXml).
    public const int Normal = 0;
    public const int HeadRequired = 1;
    public const int HeadOptional = 2;
    public const int Title = 3;
    public const int Text = 4;
    public const int Bold = 5;
    public const int Note = 6;
    public const int Example = 7;
    public const int Wrap = 8;

    public sealed class Cell
    {
        public string Text { get; init; } = "";
        public int Style { get; init; }
    }

    public sealed class Sheet
    {
        public string Name { get; init; } = "Sheet1";
        public List<double> Widths { get; } = [];
        /// <summary>Style given to every column (Text keeps typed IDs / phones / dates as text in Excel).</summary>
        public int ColumnStyle { get; set; }
        public int FreezeRows { get; set; }
        public bool Selected { get; set; }
        public List<List<Cell>> Rows { get; } = [];
        public List<(int Column, int FirstRow, int LastRow, string Formula)> Lists { get; } = [];

        public void Add(params (string Text, int Style)[] cells) =>
            Rows.Add(cells.Select(c => new Cell { Text = c.Text ?? "", Style = c.Style }).ToList());

        public void Blank() => Rows.Add([]);
    }

    public static byte[] Write(IReadOnlyList<Sheet> sheets)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var types = new StringBuilder();
            types.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            types.Append("<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">");
            types.Append("<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>");
            types.Append("<Default Extension=\"xml\" ContentType=\"application/xml\"/>");
            types.Append("<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>");
            types.Append("<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>");
            for (var i = 0; i < sheets.Count; i++)
                types.Append($"<Override PartName=\"/xl/worksheets/sheet{i + 1}.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>");
            types.Append("</Types>");
            Put(zip, "[Content_Types].xml", types.ToString());

            Put(zip, "_rels/.rels",
                "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/>" +
                "</Relationships>");

            var wb = new StringBuilder();
            wb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            wb.Append("<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets>");
            for (var i = 0; i < sheets.Count; i++)
                wb.Append($"<sheet name=\"{Esc(SheetName(sheets[i].Name))}\" sheetId=\"{i + 1}\" r:id=\"rId{i + 1}\"/>");
            wb.Append("</sheets></workbook>");
            Put(zip, "xl/workbook.xml", wb.ToString());

            var rels = new StringBuilder();
            rels.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            rels.Append("<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">");
            for (var i = 0; i < sheets.Count; i++)
                rels.Append($"<Relationship Id=\"rId{i + 1}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet{i + 1}.xml\"/>");
            rels.Append($"<Relationship Id=\"rId{sheets.Count + 1}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>");
            rels.Append("</Relationships>");
            Put(zip, "xl/_rels/workbook.xml.rels", rels.ToString());

            Put(zip, "xl/styles.xml", StylesXml);

            for (var i = 0; i < sheets.Count; i++)
                Put(zip, $"xl/worksheets/sheet{i + 1}.xml", SheetXml(sheets[i]));
        }

        return ms.ToArray();
    }

    private static string SheetXml(Sheet sheet)
    {
        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
        sb.Append("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">");
        sb.Append("<sheetViews><sheetView workbookViewId=\"0\"");
        if (sheet.Selected)
            sb.Append(" tabSelected=\"1\"");
        sb.Append('>');
        if (sheet.FreezeRows > 0)
            sb.Append($"<pane ySplit=\"{sheet.FreezeRows}\" topLeftCell=\"A{sheet.FreezeRows + 1}\" activePane=\"bottomLeft\" state=\"frozen\"/>");
        sb.Append("</sheetView></sheetViews>");
        sb.Append("<sheetFormatPr defaultRowHeight=\"15\"/>");
        if (sheet.Widths.Count > 0)
        {
            sb.Append("<cols>");
            for (var c = 0; c < sheet.Widths.Count; c++)
            {
                var style = sheet.ColumnStyle > 0 ? $" style=\"{sheet.ColumnStyle}\"" : "";
                sb.Append($"<col min=\"{c + 1}\" max=\"{c + 1}\" width=\"{sheet.Widths[c].ToString("0.##", CultureInfo.InvariantCulture)}\" customWidth=\"1\"{style}/>");
            }
            sb.Append("</cols>");
        }

        sb.Append("<sheetData>");
        for (var r = 0; r < sheet.Rows.Count; r++)
        {
            var row = sheet.Rows[r];
            sb.Append($"<row r=\"{r + 1}\">");
            for (var c = 0; c < row.Count; c++)
            {
                var cell = row[c];
                var style = cell.Style > 0 ? $" s=\"{cell.Style}\"" : "";
                if (string.IsNullOrEmpty(cell.Text))
                {
                    if (cell.Style > 0)
                        sb.Append($"<c r=\"{ColumnName(c)}{r + 1}\"{style}/>");
                    continue;
                }
                sb.Append($"<c r=\"{ColumnName(c)}{r + 1}\"{style} t=\"inlineStr\"><is><t xml:space=\"preserve\">{Esc(cell.Text)}</t></is></c>");
            }
            sb.Append("</row>");
        }
        sb.Append("</sheetData>");

        if (sheet.Lists.Count > 0)
        {
            sb.Append($"<dataValidations count=\"{sheet.Lists.Count}\">");
            foreach (var list in sheet.Lists)
            {
                var col = ColumnName(list.Column);
                sb.Append($"<dataValidation type=\"list\" allowBlank=\"1\" showInputMessage=\"1\" showErrorMessage=\"0\" sqref=\"{col}{list.FirstRow}:{col}{list.LastRow}\"><formula1>{Esc(list.Formula)}</formula1></dataValidation>");
            }
            sb.Append("</dataValidations>");
        }

        sb.Append("<pageMargins left=\"0.5\" right=\"0.5\" top=\"0.75\" bottom=\"0.75\" header=\"0.3\" footer=\"0.3\"/>");
        sb.Append("</worksheet>");
        return sb.ToString();
    }

    private const string StylesXml =
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
        "<styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">" +
        "<fonts count=\"5\">" +
        "<font><sz val=\"11\"/><name val=\"Calibri\"/><family val=\"2\"/></font>" +
        "<font><b/><sz val=\"11\"/><color rgb=\"FFFFFFFF\"/><name val=\"Calibri\"/><family val=\"2\"/></font>" +
        "<font><b/><sz val=\"11\"/><color rgb=\"FF0F2744\"/><name val=\"Calibri\"/><family val=\"2\"/></font>" +
        "<font><b/><sz val=\"14\"/><color rgb=\"FF0F766E\"/><name val=\"Calibri\"/><family val=\"2\"/></font>" +
        "<font><i/><sz val=\"10\"/><color rgb=\"FF475569\"/><name val=\"Calibri\"/><family val=\"2\"/></font>" +
        "</fonts>" +
        "<fills count=\"5\">" +
        "<fill><patternFill patternType=\"none\"/></fill>" +
        "<fill><patternFill patternType=\"gray125\"/></fill>" +
        "<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FFB91C1C\"/><bgColor indexed=\"64\"/></patternFill></fill>" +
        "<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FFDBEAFE\"/><bgColor indexed=\"64\"/></patternFill></fill>" +
        "<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FFFEF9C3\"/><bgColor indexed=\"64\"/></patternFill></fill>" +
        "</fills>" +
        "<borders count=\"2\">" +
        "<border><left/><right/><top/><bottom/><diagonal/></border>" +
        "<border><left style=\"thin\"><color rgb=\"FF94A3B8\"/></left><right style=\"thin\"><color rgb=\"FF94A3B8\"/></right><top style=\"thin\"><color rgb=\"FF94A3B8\"/></top><bottom style=\"thin\"><color rgb=\"FF94A3B8\"/></bottom><diagonal/></border>" +
        "</borders>" +
        "<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>" +
        "<cellXfs count=\"9\">" +
        "<xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/>" +
        "<xf numFmtId=\"49\" fontId=\"1\" fillId=\"2\" borderId=\"1\" xfId=\"0\" applyNumberFormat=\"1\" applyFont=\"1\" applyFill=\"1\" applyBorder=\"1\" applyAlignment=\"1\"><alignment vertical=\"center\" wrapText=\"1\"/></xf>" +
        "<xf numFmtId=\"49\" fontId=\"2\" fillId=\"3\" borderId=\"1\" xfId=\"0\" applyNumberFormat=\"1\" applyFont=\"1\" applyFill=\"1\" applyBorder=\"1\" applyAlignment=\"1\"><alignment vertical=\"center\" wrapText=\"1\"/></xf>" +
        "<xf numFmtId=\"0\" fontId=\"3\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyFont=\"1\"/>" +
        "<xf numFmtId=\"49\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyNumberFormat=\"1\"/>" +
        "<xf numFmtId=\"49\" fontId=\"2\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyNumberFormat=\"1\" applyFont=\"1\"/>" +
        "<xf numFmtId=\"49\" fontId=\"4\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyNumberFormat=\"1\" applyFont=\"1\" applyAlignment=\"1\"><alignment vertical=\"top\" wrapText=\"1\"/></xf>" +
        "<xf numFmtId=\"49\" fontId=\"0\" fillId=\"4\" borderId=\"1\" xfId=\"0\" applyNumberFormat=\"1\" applyFill=\"1\" applyBorder=\"1\"/>" +
        "<xf numFmtId=\"49\" fontId=\"0\" fillId=\"0\" borderId=\"1\" xfId=\"0\" applyNumberFormat=\"1\" applyBorder=\"1\" applyAlignment=\"1\"><alignment vertical=\"top\" wrapText=\"1\"/></xf>" +
        "</cellXfs>" +
        "<cellStyles count=\"1\"><cellStyle name=\"Normal\" xfId=\"0\" builtinId=\"0\"/></cellStyles>" +
        "</styleSheet>";

    /// <summary>
    /// Reads one worksheet (by name, else the first one) into rows of cell text. Shared strings, inline strings,
    /// numbers and booleans are returned as text; numbers use the invariant culture with no thousands separator, so
    /// a phone typed as a number comes back as "1712345678" (the caller restores the leading zero).
    /// </summary>
    public static List<(int Row, string[] Cells)> Read(Stream stream, string? preferredSheet = null)
    {
        XNamespace m = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        XNamespace r = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        XNamespace pr = "http://schemas.openxmlformats.org/package/2006/relationships";

        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        var workbook = Load(zip, "xl/workbook.xml") ?? throw new InvalidDataException("workbook.xml missing");
        var sheets = workbook.Root?.Element(m + "sheets")?.Elements(m + "sheet").ToList() ?? [];
        if (sheets.Count == 0)
            throw new InvalidDataException("no sheets");
        var sheet = sheets.FirstOrDefault(s => string.Equals((string?)s.Attribute("name"), preferredSheet, StringComparison.OrdinalIgnoreCase))
                    ?? sheets[0];
        var relId = (string?)sheet.Attribute(r + "id") ?? "";

        var path = "xl/worksheets/sheet1.xml";
        var rels = Load(zip, "xl/_rels/workbook.xml.rels");
        var target = rels?.Root?.Elements(pr + "Relationship")
            .FirstOrDefault(x => (string?)x.Attribute("Id") == relId)?.Attribute("Target")?.Value;
        if (!string.IsNullOrWhiteSpace(target))
            path = target.StartsWith('/') ? target.TrimStart('/') : "xl/" + target.Replace("\\", "/");

        var shared = new List<string>();
        var sst = Load(zip, "xl/sharedStrings.xml");
        if (sst?.Root is not null)
        {
            foreach (var si in sst.Root.Elements(m + "si"))
                shared.Add(string.Concat(si.Descendants(m + "t").Where(t => t.Parent?.Name != m + "rPh").Select(t => t.Value)));
        }

        var doc = Load(zip, path) ?? throw new InvalidDataException("sheet missing");
        var result = new List<(int Row, string[] Cells)>();
        var data = doc.Root?.Element(m + "sheetData");
        if (data is null)
            return result;

        var rowIndex = 0;
        foreach (var row in data.Elements(m + "row"))
        {
            rowIndex = int.TryParse((string?)row.Attribute("r"), out var rn) ? rn : rowIndex + 1;
            var cells = new Dictionary<int, string>();
            var next = 0;
            foreach (var c in row.Elements(m + "c"))
            {
                var col = ColumnIndex((string?)c.Attribute("r")) ?? next;
                next = col + 1;
                var type = (string?)c.Attribute("t") ?? "n";
                string value;
                switch (type)
                {
                    case "s":
                        value = int.TryParse(c.Element(m + "v")?.Value, out var si) && si >= 0 && si < shared.Count ? shared[si] : "";
                        break;
                    case "inlineStr":
                        value = string.Concat(c.Element(m + "is")?.Descendants(m + "t").Select(t => t.Value) ?? []);
                        break;
                    case "b":
                        value = c.Element(m + "v")?.Value == "1" ? "TRUE" : "FALSE";
                        break;
                    case "e":
                        value = "";
                        break;
                    case "str":
                        value = c.Element(m + "v")?.Value ?? "";
                        break;
                    default:
                        value = NumberText(c.Element(m + "v")?.Value ?? "");
                        break;
                }
                cells[col] = value;
            }

            if (cells.Count == 0)
                continue;
            var arr = new string[cells.Keys.Max() + 1];
            for (var i = 0; i < arr.Length; i++)
                arr[i] = cells.TryGetValue(i, out var v) ? v : "";
            result.Add((rowIndex, arr));
        }

        return result;
    }

    private static string NumberText(string raw)
    {
        if (raw.Length == 0)
            return "";
        if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
            return raw;
        if (Math.Abs(d) < 1e15 && Math.Abs(d - Math.Round(d)) < 1e-9)
            return Math.Round(d).ToString("0", CultureInfo.InvariantCulture);
        return d.ToString("0.##########", CultureInfo.InvariantCulture);
    }

    private static XDocument? Load(ZipArchive zip, string path)
    {
        var entry = zip.GetEntry(path)
                    ?? zip.Entries.FirstOrDefault(e => string.Equals(e.FullName, path, StringComparison.OrdinalIgnoreCase));
        if (entry is null)
            return null;
        using var s = entry.Open();
        return XDocument.Load(s);
    }

    private static void Put(ZipArchive zip, string path, string xml)
    {
        var entry = zip.CreateEntry(path, CompressionLevel.Optimal);
        using var s = entry.Open();
        var bytes = new UTF8Encoding(false).GetBytes(xml);
        s.Write(bytes, 0, bytes.Length);
    }

    private static string SheetName(string name)
    {
        var clean = new string((name ?? "Sheet").Where(ch => ch is not ('\\' or '/' or '?' or '*' or '[' or ']' or ':')).ToArray()).Trim();
        if (clean.Length == 0)
            clean = "Sheet";
        return clean.Length > 31 ? clean[..31] : clean;
    }

    public static string ColumnName(int index)
    {
        var n = index + 1;
        var name = "";
        while (n > 0)
        {
            var rem = (n - 1) % 26;
            name = (char)('A' + rem) + name;
            n = (n - 1) / 26;
        }
        return name;
    }

    private static int? ColumnIndex(string? cellRef)
    {
        if (string.IsNullOrEmpty(cellRef))
            return null;
        var n = 0;
        var any = false;
        foreach (var ch in cellRef)
        {
            if (ch is >= 'A' and <= 'Z')
                n = n * 26 + (ch - 'A' + 1);
            else if (ch is >= 'a' and <= 'z')
                n = n * 26 + (ch - 'a' + 1);
            else
                break;
            any = true;
        }
        return any ? n - 1 : null;
    }

    private static string Esc(string text)
    {
        var sb = new StringBuilder(text.Length + 8);
        foreach (var ch in text)
        {
            switch (ch)
            {
                case '&': sb.Append("&amp;"); break;
                case '<': sb.Append("&lt;"); break;
                case '>': sb.Append("&gt;"); break;
                case '"': sb.Append("&quot;"); break;
                case '\t': case '\n': case '\r': sb.Append(ch); break;
                default:
                    if (ch >= 0x20 && ch != '\uFFFE' && ch != '\uFFFF')
                        sb.Append(ch);
                    break;
            }
        }
        return sb.ToString();
    }
}