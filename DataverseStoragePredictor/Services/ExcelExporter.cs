using DataverseStoragePredictor.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace DataverseStoragePredictor.Services
{
    /// <summary>Writes a minimal Office Open XML workbook (.xlsx) with no external dependencies:
    /// inline strings, plain numeric cells, one sheet.</summary>
    public static class ExcelExporter
    {
        private static readonly string[] Headers =
        {
            "Display name", "Logical name", "Physical name", "Records",
            "Consumed bytes", "Bytes / record", "Monthly growth bytes",
            "Projected records", "Predicted bytes"
        };

        public static void Write(string path, IList<TableStorageRow> rows)
        {
            using (var stream = File.Create(path))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                AddEntry(zip, "[Content_Types].xml",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                    "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
                    "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
                    "<Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
                    "<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>" +
                    "<Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>" +
                    "<Override PartName=\"/xl/tables/table1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.table+xml\"/>" +
                    "</Types>");

                AddEntry(zip, "_rels/.rels",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                    "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                    "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/>" +
                    "</Relationships>");

                AddEntry(zip, "xl/workbook.xml",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                    "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" " +
                    "xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">" +
                    "<sheets><sheet name=\"Storage\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>");

                AddEntry(zip, "xl/_rels/workbook.xml.rels",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                    "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                    "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/>" +
                    "</Relationships>");

                AddEntry(zip, "xl/worksheets/_rels/sheet1.xml.rels",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                    "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                    "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/table\" Target=\"../tables/table1.xml\"/>" +
                    "</Relationships>");

                AddEntry(zip, "xl/worksheets/sheet1.xml", BuildSheet(rows));
                AddEntry(zip, "xl/tables/table1.xml", BuildTable(rows.Count));
            }
        }

        private static string BuildSheet(IList<TableStorageRow> rows)
        {
            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            sb.Append("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" ");
            sb.Append("xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheetData>");

            sb.Append("<row r=\"1\">");
            for (int i = 0; i < Headers.Length; i++)
            {
                AppendText(sb, Cell(i, 1), Headers[i]);
            }
            sb.Append("</row>");

            int rowIndex = 2;
            foreach (var row in rows)
            {
                sb.Append("<row r=\"").Append(rowIndex).Append("\">");
                AppendText(sb, Cell(0, rowIndex), row.DisplayName);
                AppendText(sb, Cell(1, rowIndex), row.LogicalName);
                AppendText(sb, Cell(2, rowIndex), row.TableName);
                AppendNumber(sb, Cell(3, rowIndex), row.RecordCount);
                AppendNumber(sb, Cell(4, rowIndex), row.ConsumedBytes);
                AppendNumber(sb, Cell(5, rowIndex), row.BytesPerRecord);
                AppendNumber(sb, Cell(6, rowIndex), row.MonthlyGrowthBytes);
                AppendNumber(sb, Cell(7, rowIndex), row.ProjectedRecords);
                AppendNumber(sb, Cell(8, rowIndex), row.PredictedBytes);
                sb.Append("</row>");
                rowIndex++;
            }

            sb.Append("</sheetData>");
            sb.Append("<tableParts count=\"1\"><tablePart r:id=\"rId1\"/></tableParts>");
            sb.Append("</worksheet>");
            return sb.ToString();
        }

        /// <summary>An Excel table (ListObject) over the data range: banded rows plus
        /// filter/sort dropdowns on every column.</summary>
        private static string BuildTable(int dataRowCount)
        {
            var range = "A1:" + (char)('A' + Headers.Length - 1) + (dataRowCount + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            sb.Append("<table xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" ");
            sb.Append("id=\"1\" name=\"StorageData\" displayName=\"StorageData\" ref=\"").Append(range).Append("\">");
            sb.Append("<autoFilter ref=\"").Append(range).Append("\"/>");
            sb.Append("<tableColumns count=\"").Append(Headers.Length).Append("\">");
            for (int i = 0; i < Headers.Length; i++)
            {
                sb.Append("<tableColumn id=\"").Append(i + 1).Append("\" name=\"").Append(Escape(Headers[i])).Append("\"/>");
            }
            sb.Append("</tableColumns>");
            sb.Append("<tableStyleInfo name=\"TableStyleMedium2\" showFirstColumn=\"0\" showLastColumn=\"0\" showRowStripes=\"1\" showColumnStripes=\"0\"/>");
            sb.Append("</table>");
            return sb.ToString();
        }

        /// <summary>A1-style reference for a zero-based column and one-based row.</summary>
        private static string Cell(int column, int row)
        {
            return (char)('A' + column) + row.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        private static void AppendText(StringBuilder sb, string cellRef, string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                sb.Append("<c r=\"").Append(cellRef).Append("\"/>");
                return;
            }
            sb.Append("<c r=\"").Append(cellRef).Append("\" t=\"inlineStr\"><is><t>")
              .Append(Escape(value)).Append("</t></is></c>");
        }

        private static void AppendNumber(StringBuilder sb, string cellRef, double? value)
        {
            if (!value.HasValue)
            {
                sb.Append("<c r=\"").Append(cellRef).Append("\"/>");
                return;
            }
            sb.Append("<c r=\"").Append(cellRef).Append("\"><v>")
              .Append(value.Value.ToString("R", System.Globalization.CultureInfo.InvariantCulture))
              .Append("</v></c>");
        }

        private static void AppendNumber(StringBuilder sb, string cellRef, long? value)
        {
            AppendNumber(sb, cellRef, value.HasValue ? (double?)value.Value : null);
        }

        private static string Escape(string value)
        {
            return value
                .Replace("&", "&amp;")
                .Replace("<", "&lt;")
                .Replace(">", "&gt;")
                .Replace("\"", "&quot;");
        }

        private static void AddEntry(ZipArchive zip, string name, string content)
        {
            var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
            using (var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false)))
            {
                writer.Write(content);
            }
        }
    }
}
