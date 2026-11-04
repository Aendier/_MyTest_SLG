using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Serialization;

namespace UIR.EditorTools.PrefabCapture
{
    // 仅使用托管文件与 XML API；本类的所有调用均由后台任务执行。
    internal static class PrefabCaptureOutput
    {
        private const string SheetNs = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        private const string RelNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        private const string PackageRelNs = "http://schemas.openxmlformats.org/package/2006/relationships";
        private const string DrawingNs = "http://schemas.openxmlformats.org/drawingml/2006/spreadsheetDrawing";
        private const string ArtNs = "http://schemas.openxmlformats.org/drawingml/2006/main";

        public static string ManifestPath(string workbook) { return workbook + ".capture.xml"; }

        public static CaptureManifest Load(string workbook)
        {
            string path = ManifestPath(workbook);
            if (!File.Exists(path)) return null;
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
            using (var reader = XmlReader.Create(path, settings))
                return (CaptureManifest)new XmlSerializer(typeof(CaptureManifest)).Deserialize(reader);
        }

        public static void SaveManifest(CaptureManifest manifest)
        {
            AtomicWrite(ManifestPath(manifest.WorkbookPath), stream =>
                new XmlSerializer(typeof(CaptureManifest)).Serialize(stream, manifest));
        }

        public static void WritePng(string path, byte[] bytes)
        {
            AtomicWrite(path, stream => stream.Write(bytes, 0, bytes.Length));
        }

        public static CaptureInspectionCache LoadInspectionCache(string path)
        {
            if (!File.Exists(path)) return null;
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
            using (var reader = XmlReader.Create(path, settings))
                return (CaptureInspectionCache)new XmlSerializer(typeof(CaptureInspectionCache)).Deserialize(reader);
        }

        public static void SaveInspectionCache(string path, CaptureInspectionCache cache)
        {
            AtomicWrite(path, stream => new XmlSerializer(typeof(CaptureInspectionCache)).Serialize(stream, cache));
        }

        // 同目录临时文件 + 原子替换。Excel 占用目标文件时保留旧文件与续作清单。
        private static void AtomicWrite(string path, Action<Stream> write)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    write(stream);
                    stream.Flush(true);
                }
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        public static void WriteWorkbook(CaptureManifest manifest)
        {
            var sheets = BuildSheets(manifest);
            AtomicWrite(manifest.WorkbookPath, stream =>
            {
                using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
                {
                    WriteContentTypes(zip, sheets);
                    WriteRelationships(zip, "_rels/.rels", new[] { new Relationship("rId1", "officeDocument", "xl/workbook.xml") });
                    Xml(zip, "xl/workbook.xml", x =>
                    {
                        x.WriteStartElement("workbook", SheetNs);
                        x.WriteAttributeString("xmlns", "r", null, RelNs);
                        x.WriteStartElement("sheets", SheetNs);
                        for (int i = 0; i < sheets.Count; ++i)
                        {
                            x.WriteStartElement("sheet", SheetNs);
                            x.WriteAttributeString("name", sheets[i].Name);
                            x.WriteAttributeString("sheetId", (i + 1).ToString());
                            x.WriteAttributeString("r", "id", RelNs, "rId" + (i + 1));
                            x.WriteEndElement();
                        }
                        x.WriteEndElement(); x.WriteEndElement();
                    });
                    WriteRelationships(zip, "xl/_rels/workbook.xml.rels", sheets.Select((sheet, i) =>
                        new Relationship("rId" + (i + 1), "worksheet", "worksheets/sheet" + (i + 1) + ".xml")));
                    for (int i = 0; i < sheets.Count; ++i)
                    {
                        int sheetId = i + 1;
                        WorksheetData sheet = sheets[i];
                        WriteSheet(zip, manifest, sheet, sheetId);
                        if (sheet.Images.Count == 0) continue;
                        WriteRelationships(zip, "xl/worksheets/_rels/sheet" + sheetId + ".xml.rels",
                            new[] { new Relationship("rId1", "drawing", "../drawings/drawing" + sheetId + ".xml") });
                        WriteDrawing(zip, manifest, sheet, sheetId);
                        var links = new List<Relationship>();
                        for (int imageIndex = 0; imageIndex < sheet.Images.Count; ++imageIndex)
                        {
                            // 图片名包含 Sheet 编号，防止不同 Sheet 的关系指向同一张图。
                            string name = "image" + sheetId + "_" + (imageIndex + 1) + ".png";
                            links.Add(new Relationship("rId" + (imageIndex + 1), "image", "../media/" + name));
                            using (var target = zip.CreateEntry("xl/media/" + name, CompressionLevel.NoCompression).Open())
                            using (var source = File.OpenRead(sheet.Images[imageIndex].PngPath)) source.CopyTo(target);
                        }
                        WriteRelationships(zip, "xl/drawings/_rels/drawing" + sheetId + ".xml.rels", links);
                    }
                }
            });
        }

        private sealed class WorksheetData
        {
            public string Name;
            public List<CaptureRow> Rows;
            public List<CaptureRow> Images;
        }

        private static List<WorksheetData> BuildSheets(CaptureManifest manifest)
        {
            string[] roots = (manifest.SourceFolders ?? new List<string>()).Where(path => !string.IsNullOrEmpty(path))
                .Select(path => path.Replace('\\', '/').TrimEnd('/')).Distinct(StringComparer.Ordinal)
                .OrderByDescending(path => path.Length).ThenBy(path => path, StringComparer.Ordinal).ToArray();
            var sheets = new List<WorksheetData>();
            var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var group in manifest.Rows.GroupBy(row => GetSheetFolder(row.AssetPath, roots)).OrderBy(group => group.Key, StringComparer.Ordinal))
            {
                string name = string.IsNullOrEmpty(group.Key) ? "Prefab 截图" : Path.GetFileName(group.Key);
                sheets.Add(new WorksheetData
                {
                    Name = UniqueSheetName(name, usedNames), Rows = group.ToList(),
                    Images = group.Where(row => row.Status == "成功" && File.Exists(row.PngPath)).ToList()
                });
            }
            if (sheets.Count == 0) sheets.Add(new WorksheetData { Name = "Prefab 截图", Rows = new List<CaptureRow>(), Images = new List<CaptureRow>() });
            return sheets;
        }

        private static string GetSheetFolder(string assetPath, string[] roots)
        {
            string path = (assetPath ?? "").Replace('\\', '/');
            // 重叠扫描范围采用最具体的根目录，目录选择顺序不影响分组或续作。
            foreach (string root in roots)
            {
                if (!path.StartsWith(root + "/", StringComparison.Ordinal)) continue;
                int separator = path.IndexOf('/', root.Length + 1);
                return separator < 0 ? root : path.Substring(0, separator);
            }
            return "";
        }

        private static string UniqueSheetName(string name, HashSet<string> usedNames)
        {
            string cleaned = new string(CleanText(name).Select(c => c < 32 || "[]:*?/\\".IndexOf(c) >= 0 ? '_' : c).ToArray()).Trim('\'');
            if (string.IsNullOrWhiteSpace(cleaned)) cleaned = "Sheet";
            // Excel Sheet 名不区分大小写、最长 31 个字符，History 为保留名称。
            string suffix = cleaned.Equals("History", StringComparison.OrdinalIgnoreCase) ? " (1)" : "";
            for (int index = 2; ; ++index)
            {
                int length = Math.Min(cleaned.Length, 31 - suffix.Length);
                if (char.IsHighSurrogate(cleaned[length - 1])) --length;
                string candidate = cleaned.Substring(0, length).TrimEnd('\'') + suffix;
                if (usedNames.Add(candidate)) return candidate;
                suffix = " (" + index + ")";
            }
        }

        private static void WriteSheet(ZipArchive zip, CaptureManifest manifest, WorksheetData sheet, int sheetId)
        {
            Xml(zip, "xl/worksheets/sheet" + sheetId + ".xml", x =>
            {
                x.WriteStartElement("worksheet", SheetNs);
                x.WriteAttributeString("xmlns", "r", null, RelNs);
                x.WriteStartElement("sheetViews", SheetNs);
                x.WriteStartElement("sheetView", SheetNs); x.WriteAttributeString("workbookViewId", "0");
                x.WriteStartElement("pane", SheetNs);
                x.WriteAttributeString("ySplit", "1"); x.WriteAttributeString("topLeftCell", "A2");
                x.WriteAttributeString("activePane", "bottomLeft"); x.WriteAttributeString("state", "frozen");
                x.WriteEndElement(); x.WriteEndElement(); x.WriteEndElement();
                x.WriteStartElement("cols", SheetNs);
                double[] widths = { 9, (manifest.ThumbnailSize + 16) / 7.0, 36, 90, 55 };
                for (int i = 0; i < widths.Length; ++i)
                {
                    x.WriteStartElement("col", SheetNs);
                    x.WriteAttributeString("min", (i + 1).ToString()); x.WriteAttributeString("max", (i + 1).ToString());
                    x.WriteAttributeString("width", widths[i].ToString(CultureInfo.InvariantCulture));
                    x.WriteAttributeString("customWidth", "1"); x.WriteEndElement();
                }
                x.WriteEndElement();
                x.WriteStartElement("sheetData", SheetNs);
                WriteRow(x, 1, new[] { "序号", "截图", "名称", "路径", "状态/错误" }, 24);
                for (int i = 0; i < sheet.Rows.Count; ++i)
                {
                    CaptureRow row = sheet.Rows[i];
                    // 图片已嵌入工作簿；PNG 路径只保存在续作清单中，状态列仍置于最后。
                    WriteRow(x, i + 2, new[] { row.Number.ToString(), "", row.Name, row.AssetPath,
                        row.Status + (string.IsNullOrEmpty(row.Error) ? "" : "：" + row.Error) }, (manifest.ThumbnailSize + 12) * 0.75);
                }
                x.WriteEndElement();
                x.WriteStartElement("autoFilter", SheetNs);
                x.WriteAttributeString("ref", "A1:E" + (sheet.Rows.Count + 1)); x.WriteEndElement();
                if (sheet.Images.Count > 0)
                {
                    x.WriteStartElement("drawing", SheetNs); x.WriteAttributeString("r", "id", RelNs, "rId1"); x.WriteEndElement();
                }
                x.WriteEndElement();
            });
        }

        private static void WriteRow(XmlWriter x, int rowIndex, string[] cells, double height)
        {
            x.WriteStartElement("row", SheetNs); x.WriteAttributeString("r", rowIndex.ToString());
            x.WriteAttributeString("ht", height.ToString(CultureInfo.InvariantCulture)); x.WriteAttributeString("customHeight", "1");
            for (int i = 0; i < cells.Length; ++i)
            {
                x.WriteStartElement("c", SheetNs); x.WriteAttributeString("r", ((char)('A' + i)).ToString() + rowIndex);
                // inlineStr 不把名称中的 '=' 等字符当公式，且不依赖共享字符串表。
                x.WriteAttributeString("t", "inlineStr"); x.WriteStartElement("is", SheetNs); x.WriteStartElement("t", SheetNs);
                x.WriteAttributeString("xml", "space", "http://www.w3.org/XML/1998/namespace", "preserve");
                x.WriteString(CleanText(cells[i]));
                x.WriteEndElement(); x.WriteEndElement(); x.WriteEndElement();
            }
            x.WriteEndElement();
        }

        private static string CleanText(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            var result = new StringBuilder();
            for (int i = 0; i < value.Length; ++i)
            {
                char c = value[i];
                if (char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
                { result.Append(c); result.Append(value[++i]); }
                else if (XmlConvert.IsXmlChar(c)) result.Append(c);
            }
            return result.Length > 32767 ? result.ToString(0, 32767) : result.ToString();
        }

        private static void WriteDrawing(ZipArchive zip, CaptureManifest manifest, WorksheetData sheet, int sheetId)
        {
            List<CaptureRow> images = sheet.Images;
            Xml(zip, "xl/drawings/drawing" + sheetId + ".xml", x =>
            {
                x.WriteStartElement("xdr", "wsDr", DrawingNs); x.WriteAttributeString("xmlns", "a", null, ArtNs);
                for (int i = 0; i < images.Count; ++i)
                {
                    int rowIndex = sheet.Rows.IndexOf(images[i]) + 1;
                    double scale = (double)manifest.ThumbnailSize / Math.Max(manifest.Width, manifest.Height);
                    long cx = (long)(manifest.Width * scale * 9525), cy = (long)(manifest.Height * scale * 9525);
                    x.WriteStartElement("xdr", "oneCellAnchor", DrawingNs);
                    x.WriteStartElement("xdr", "from", DrawingNs);
                    Element(x, "col", "1"); Element(x, "colOff", "57150"); Element(x, "row", rowIndex.ToString()); Element(x, "rowOff", "57150");
                    x.WriteEndElement();
                    x.WriteStartElement("xdr", "ext", DrawingNs); x.WriteAttributeString("cx", cx.ToString()); x.WriteAttributeString("cy", cy.ToString()); x.WriteEndElement();
                    x.WriteStartElement("xdr", "pic", DrawingNs);
                    x.WriteStartElement("xdr", "nvPicPr", DrawingNs);
                    x.WriteStartElement("xdr", "cNvPr", DrawingNs); x.WriteAttributeString("id", (i + 1).ToString());
                    x.WriteAttributeString("name", "Prefab " + images[i].Number); x.WriteEndElement();
                    x.WriteStartElement("xdr", "cNvPicPr", DrawingNs); x.WriteEndElement(); x.WriteEndElement();
                    x.WriteStartElement("xdr", "blipFill", DrawingNs);
                    x.WriteStartElement("a", "blip", ArtNs); x.WriteAttributeString("r", "embed", RelNs, "rId" + (i + 1)); x.WriteEndElement();
                    x.WriteStartElement("a", "stretch", ArtNs); x.WriteStartElement("a", "fillRect", ArtNs); x.WriteEndElement(); x.WriteEndElement(); x.WriteEndElement();
                    x.WriteStartElement("xdr", "spPr", DrawingNs);
                    x.WriteStartElement("a", "prstGeom", ArtNs); x.WriteAttributeString("prst", "rect");
                    x.WriteStartElement("a", "avLst", ArtNs); x.WriteEndElement(); x.WriteEndElement(); x.WriteEndElement();
                    x.WriteEndElement();
                    x.WriteStartElement("xdr", "clientData", DrawingNs); x.WriteEndElement(); x.WriteEndElement();
                }
                x.WriteEndElement();
            });
        }

        private static void Element(XmlWriter x, string name, string value) { x.WriteElementString("xdr", name, DrawingNs, value); }

        private sealed class Relationship
        {
            public string Id, Type, Target;
            public Relationship(string id, string type, string target) { Id = id; Type = type; Target = target; }
        }

        private static void WriteRelationships(ZipArchive zip, string path, IEnumerable<Relationship> links)
        {
            Xml(zip, path, x =>
            {
                x.WriteStartElement("Relationships", PackageRelNs);
                foreach (var link in links)
                {
                    x.WriteStartElement("Relationship", PackageRelNs); x.WriteAttributeString("Id", link.Id);
                    x.WriteAttributeString("Type", RelNs + "/" + link.Type); x.WriteAttributeString("Target", link.Target); x.WriteEndElement();
                }
                x.WriteEndElement();
            });
        }

        private static void WriteContentTypes(ZipArchive zip, List<WorksheetData> sheets)
        {
            const string ns = "http://schemas.openxmlformats.org/package/2006/content-types";
            Xml(zip, "[Content_Types].xml", x =>
            {
                x.WriteStartElement("Types", ns);
                string[,] defaults = { { "rels", "application/vnd.openxmlformats-package.relationships+xml" }, { "xml", "application/xml" }, { "png", "image/png" } };
                for (int i = 0; i < defaults.GetLength(0); i++)
                {
                    x.WriteStartElement("Default", ns); x.WriteAttributeString("Extension", defaults[i, 0]); x.WriteAttributeString("ContentType", defaults[i, 1]); x.WriteEndElement();
                }
                x.WriteStartElement("Override", ns); x.WriteAttributeString("PartName", "/xl/workbook.xml");
                x.WriteAttributeString("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"); x.WriteEndElement();
                for (int i = 0; i < sheets.Count; ++i)
                {
                    x.WriteStartElement("Override", ns); x.WriteAttributeString("PartName", "/xl/worksheets/sheet" + (i + 1) + ".xml");
                    x.WriteAttributeString("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"); x.WriteEndElement();
                    if (sheets[i].Images.Count == 0) continue;
                    x.WriteStartElement("Override", ns); x.WriteAttributeString("PartName", "/xl/drawings/drawing" + (i + 1) + ".xml");
                    x.WriteAttributeString("ContentType", "application/vnd.openxmlformats-officedocument.drawing+xml"); x.WriteEndElement();
                }
                x.WriteEndElement();
            });
        }

        private static void Xml(ZipArchive zip, string path, Action<XmlWriter> write)
        {
            using (var stream = zip.CreateEntry(path, CompressionLevel.Fastest).Open())
            using (var writer = XmlWriter.Create(stream, new XmlWriterSettings { Encoding = new UTF8Encoding(false), CloseOutput = false })) write(writer);
        }
    }
}
