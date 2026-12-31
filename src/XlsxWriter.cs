using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace OFluid
{
    public sealed class XlsxSheet
    {
        public string Name { get; set; } = "Sheet";
        public List<string> Headers { get; set; } = new();
        public List<object[]> Rows { get; set; } = new();
        public List<string> Notes { get; set; } = new();
        public bool LastRowIsTotal { get; set; }
    }

    /// <summary>
    /// Minimal, dependency-free OOXML (.xlsx) writer using System.IO.Compression.ZipArchive.
    /// Zero NuGet packages, zero AssemblyResolve risks inside AutoCAD net48/net8/net10.
    /// </summary>
    public static class XlsxWriter
    {
        static readonly UTF8Encoding Utf8NoBom = new(false);

        public static void Write(string path, IReadOnlyList<XlsxSheet> sheets)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
            WriteToStream(fs, sheets);
        }

        public static void WriteToStream(Stream stream, IReadOnlyList<XlsxSheet> sheets)
        {
            var list = (sheets == null || sheets.Count == 0)
                ? new List<XlsxSheet> { new() { Name = "Sheet1" } }
                : sheets.ToList();
            var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var names = new List<string>(list.Count);
            foreach (var s in list)
                names.Add(UniqueSheetName(s.Name, usedNames));

            using var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
            WriteEntry(zip, "[Content_Types].xml", BuildContentTypes(list.Count));
            WriteEntry(zip, "_rels/.rels", BuildRootRels());
            WriteEntry(zip, "xl/workbook.xml", BuildWorkbook(names));
            WriteEntry(zip, "xl/_rels/workbook.xml.rels", BuildWorkbookRels(list.Count));
            WriteEntry(zip, "xl/styles.xml", BuildStyles());
            for (int i = 0; i < list.Count; i++)
                WriteEntry(zip, $"xl/worksheets/sheet{i + 1}.xml", BuildSheetXml(list[i]));
        }

        static void WriteEntry(ZipArchive zip, string entryPath, string xml)
        {
            var entry = zip.CreateEntry(entryPath, CompressionLevel.Optimal);
            using var es = entry.Open();
            using var sw = new StreamWriter(es, Utf8NoBom);
            sw.Write(xml);
        }

        static string UniqueSheetName(string raw, HashSet<string> used)
        {
            var clean = new StringBuilder();
            foreach (char c in (raw ?? "Sheet"))
            {
                if (c is '[' or ']' or ':' or '*' or '?' or '/' or '\\') continue;
                if (c < 0x20) continue;
                clean.Append(c);
            }
            string s = clean.ToString().Trim().Trim('\'');
            if (s.Length == 0) s = "Sheet";
            if (s.Length > 31) s = s.Substring(0, 31).Trim();
            string candidate = s;
            int idx = 2;
            while (!used.Add(candidate))
            {
                string suf = " " + idx++;
                int keep = Math.Max(1, 31 - suf.Length);
                candidate = (s.Length > keep ? s.Substring(0, keep) : s) + suf;
            }
            return candidate;
        }

        static string Esc(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length);
            foreach (char c in s)
            {
                // Strip illegal XML 1.0 control chars
                if (c < 0x20 && c != '\t' && c != '\n' && c != '\r') continue;
                switch (c)
                {
                    case '&': sb.Append("&amp;"); break;
                    case '<': sb.Append("&lt;"); break;
                    case '>': sb.Append("&gt;"); break;
                    case '"': sb.Append("&quot;"); break;
                    case '\'': sb.Append("&apos;"); break;
                    default: sb.Append(c); break;
                }
            }
            return sb.ToString();
        }

        static string ColRef(int colZeroBased)
        {
            int n = colZeroBased + 1;
            var sb = new StringBuilder();
            while (n > 0)
            {
                int rem = (n - 1) % 26;
                sb.Insert(0, (char)('A' + rem));
                n = (n - 1) / 26;
            }
            return sb.ToString();
        }

        static string BuildContentTypes(int sheetCount)
        {
            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            sb.Append("<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">");
            sb.Append("<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>");
            sb.Append("<Default Extension=\"xml\" ContentType=\"application/xml\"/>");
            sb.Append("<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>");
            sb.Append("<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>");
            for (int i = 1; i <= sheetCount; i++)
                sb.Append($"<Override PartName=\"/xl/worksheets/sheet{i}.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>");
            sb.Append("</Types>");
            return sb.ToString();
        }

        static string BuildRootRels() =>
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
            "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/>" +
            "</Relationships>";

        static string BuildWorkbook(List<string> names)
        {
            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            sb.Append("<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">");
            sb.Append("<sheets>");
            for (int i = 0; i < names.Count; i++)
                sb.Append($"<sheet name=\"{Esc(names[i])}\" sheetId=\"{i + 1}\" r:id=\"rId{i + 1}\"/>");
            sb.Append("</sheets></workbook>");
            return sb.ToString();
        }

        static string BuildWorkbookRels(int sheetCount)
        {
            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            sb.Append("<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">");
            for (int i = 1; i <= sheetCount; i++)
                sb.Append($"<Relationship Id=\"rId{i}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet{i}.xml\"/>");
            sb.Append($"<Relationship Id=\"rId{sheetCount + 1}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>");
            sb.Append("</Relationships>");
            return sb.ToString();
        }

        // Styles: 0=normal text, 1=bold header with cream/grey fill, 2=numeric 0.00, 3=bold total (text), 4=bold total (numeric 0.00), 5=note italic
        static string BuildStyles() =>
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">" +
            "<fonts count=\"4\">" +
              "<font><sz val=\"10\"/><name val=\"Calibri\"/></font>" +
              "<font><b/><sz val=\"10\"/><color rgb=\"FF0A0A0A\"/><name val=\"Calibri\"/></font>" +
              "<font><b/><sz val=\"10\"/><name val=\"Calibri\"/></font>" +
              "<font><i/><sz val=\"9\"/><color rgb=\"FF555555\"/><name val=\"Calibri\"/></font>" +
            "</fonts>" +
            "<fills count=\"3\">" +
              "<fill><patternFill patternType=\"none\"/></fill>" +
              "<fill><patternFill patternType=\"gray125\"/></fill>" +
              "<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FFF2EBDF\"/><bgColor indexed=\"64\"/></patternFill></fill>" +
            "</fills>" +
            "<borders count=\"2\">" +
              "<border><left/><right/><top/><bottom/><diagonal/></border>" +
              "<border><left/><right/><top/><bottom style=\"thin\"><color rgb=\"FFBDB5AA\"/></bottom><diagonal/></border>" +
            "</borders>" +
            "<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>" +
            "<cellXfs count=\"6\">" +
              "<xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/>" +
              "<xf numFmtId=\"0\" fontId=\"1\" fillId=\"2\" borderId=\"1\" xfId=\"0\" applyFont=\"1\" applyFill=\"1\" applyBorder=\"1\"/>" +
              "<xf numFmtId=\"2\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyNumberFormat=\"1\"/>" +
              "<xf numFmtId=\"0\" fontId=\"2\" fillId=\"0\" borderId=\"1\" xfId=\"0\" applyFont=\"1\" applyBorder=\"1\"/>" +
              "<xf numFmtId=\"2\" fontId=\"2\" fillId=\"0\" borderId=\"1\" xfId=\"0\" applyNumberFormat=\"1\" applyFont=\"1\" applyBorder=\"1\"/>" +
              "<xf numFmtId=\"0\" fontId=\"3\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyFont=\"1\"/>" +
            "</cellXfs>" +
            "</styleSheet>";

        static string BuildSheetXml(XlsxSheet sheet)
        {
            int colCount = sheet.Headers.Count;
            foreach (var r in sheet.Rows)
                if (r != null && r.Length > colCount) colCount = r.Length;
            if (colCount == 0) colCount = 1;

            var widths = new double[colCount];
            for (int c = 0; c < sheet.Headers.Count; c++)
                widths[c] = Math.Max(widths[c], Math.Min(60, (sheet.Headers[c]?.Length ?? 0) + 4));
            foreach (var r in sheet.Rows)
            {
                if (r == null) continue;
                for (int c = 0; c < r.Length; c++)
                {
                    int len = r[c] switch
                    {
                        null => 0,
                        double d => d.ToString("0.00", CultureInfo.InvariantCulture).Length,
                        float f => f.ToString("0.00", CultureInfo.InvariantCulture).Length,
                        decimal m => m.ToString("0.00", CultureInfo.InvariantCulture).Length,
                        _ => r[c].ToString()?.Length ?? 0,
                    };
                    widths[c] = Math.Max(widths[c], Math.Min(60, len + 3));
                }
            }

            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            sb.Append("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">");
            sb.Append("<cols>");
            for (int c = 0; c < colCount; c++)
            {
                double w = Math.Max(10, widths[c]);
                sb.Append($"<col min=\"{c + 1}\" max=\"{c + 1}\" width=\"{w.ToString("0.#", CultureInfo.InvariantCulture)}\" customWidth=\"1\"/>");
            }
            sb.Append("</cols><sheetData>");

            int rowIdx = 1;
            if (sheet.Headers.Count > 0)
            {
                sb.Append($"<row r=\"{rowIdx}\">");
                for (int c = 0; c < sheet.Headers.Count; c++)
                    AppendInlineString(sb, ColRef(c) + rowIdx, sheet.Headers[c] ?? "", 1);
                sb.Append("</row>");
                rowIdx++;
            }

            for (int i = 0; i < sheet.Rows.Count; i++)
            {
                var r = sheet.Rows[i];
                bool isTotal = sheet.LastRowIsTotal && i == sheet.Rows.Count - 1;
                sb.Append($"<row r=\"{rowIdx}\">");
                if (r != null)
                {
                    for (int c = 0; c < r.Length; c++)
                    {
                        string cellRef = ColRef(c) + rowIdx;
                        var val = r[c];
                        if (val == null) continue;
                        if (val is double d && !double.IsNaN(d) && !double.IsInfinity(d))
                            AppendNumber(sb, cellRef, d, isTotal ? 4 : 2);
                        else if (val is float f && !float.IsNaN(f) && !float.IsInfinity(f))
                            AppendNumber(sb, cellRef, f, isTotal ? 4 : 2);
                        else if (val is decimal m)
                            AppendNumber(sb, cellRef, (double)m, isTotal ? 4 : 2);
                        else if (val is int iv)
                            AppendNumber(sb, cellRef, iv, isTotal ? 3 : 0);
                        else if (val is long lv)
                            AppendNumber(sb, cellRef, lv, isTotal ? 3 : 0);
                        else
                            AppendInlineString(sb, cellRef, val.ToString() ?? "", isTotal ? 3 : 0);
                    }
                }
                sb.Append("</row>");
                rowIdx++;
            }

            if (sheet.Notes != null && sheet.Notes.Count > 0)
            {
                rowIdx++; // blank row before notes
                foreach (var note in sheet.Notes)
                {
                    if (string.IsNullOrEmpty(note)) continue;
                    sb.Append($"<row r=\"{rowIdx}\">");
                    AppendInlineString(sb, "A" + rowIdx, note, 5);
                    sb.Append("</row>");
                    rowIdx++;
                }
            }

            sb.Append("</sheetData></worksheet>");
            return sb.ToString();
        }

        static void AppendInlineString(StringBuilder sb, string cellRef, string text, int style)
        {
            sb.Append($"<c r=\"{cellRef}\" t=\"inlineStr\" s=\"{style}\"><is><t xml:space=\"preserve\">{Esc(text)}</t></is></c>");
        }

        static void AppendNumber(StringBuilder sb, string cellRef, double val, int style)
        {
            sb.Append($"<c r=\"{cellRef}\" s=\"{style}\"><v>{val.ToString("0.######", CultureInfo.InvariantCulture)}</v></c>");
        }
    }
}
