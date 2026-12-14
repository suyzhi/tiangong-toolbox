using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;

namespace TianGongCadSuite {
    // 将 LineupCadPage 按公司 V3.0「LineUP第三版_CAD」12 列标准版式渲染为高清 PNG 图片：
    //   · 与 Excel 导出共用同一套 LineupCadLayout 坐标几何，所见即所得；
    //   · 供「④ 导出 → 导出位置图高清 PNG」直接分享/贴图，也供真机测试自检箭头落点精度。
    public static class LineupCadRenderer {
        public static Bitmap RenderPage(LineupProject project, LineupCadPage page, int targetWidthPx = 2200, string assetsDirOverride = null) {
            if (page == null) throw new ArgumentNullException("page");
            var byId = new Dictionary<string, LineupRecord>(StringComparer.Ordinal);
            var byNum = new Dictionary<string, LineupRecord>(StringComparer.OrdinalIgnoreCase);
            if (project != null && project.Records != null) {
                foreach (var r in project.Records) {
                    if (r == null) continue;
                    if (!string.IsNullOrEmpty(r.Id) && !byId.ContainsKey(r.Id)) byId[r.Id] = r;
                    string k = (r.Number ?? "").Trim();
                    if (k.Length > 0 && !byNum.ContainsKey(k)) byNum[k] = r;
                }
            }

            var plan = LineupCadLayout.Solve(page, 1, byId, byNum, null);
            int width = Math.Max(1000, Math.Min(3600, targetWidthPx));
            int pad = 20;
            float scale = (width - pad * 2) / (float)plan.TotalWidthEmu;
            int height = Math.Max(600, (int)Math.Ceiling(plan.TotalHeightEmu * scale) + pad * 2);

            Bitmap srcImg = null;
            try {
                string imgPath = "";
                if (!string.IsNullOrWhiteSpace(page.ImageFile)) {
                    if (Path.IsPathRooted(page.ImageFile)) imgPath = page.ImageFile;
                    else if (!string.IsNullOrWhiteSpace(assetsDirOverride)) imgPath = Path.Combine(assetsDirOverride, page.ImageFile);
                    else if (project != null) imgPath = LineupProject.ResolveCadImagePath(project.AssemblyFile, page.ImageFile);
                }
                if (!string.IsNullOrEmpty(imgPath) && File.Exists(imgPath)) {
                    using (var fs = new FileStream(imgPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    using (var tmp = Image.FromStream(fs)) {
                        srcImg = new Bitmap(tmp);
                    }
                }

                var bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(bmp)) {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
                    g.Clear(Color.White);

                    float ox = pad;
                    float oy = pad;
                    float drawW = plan.TotalWidthEmu * scale;
                    float drawH = plan.TotalHeightEmu * scale;
                    float hdrH = LineupCadLayout.RowTopEmu(3) * scale;
                    float col0 = ox;
                    float col1 = ox + LineupCadLayout.ColLeftEmu(1) * scale;
                    float col2 = ox + LineupCadLayout.ColLeftEmu(2) * scale;
                    float imgColL = ox + LineupCadLayout.ColLeftEmu(LineupCadLayout.ImageFirstCol) * scale;
                    float imgColR = ox + LineupCadLayout.ColLeftEmu(LineupCadLayout.ImageLastColExcl) * scale;
                    float col10 = ox + LineupCadLayout.ColLeftEmu(10) * scale;
                    float col11 = ox + LineupCadLayout.ColLeftEmu(11) * scale;
                    float col12 = ox + drawW;

                    using (var sfCenter = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                    using (var sfLeft = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                    using (var sfRight = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                    using (var yellowBrush = new SolidBrush(Color.FromArgb(0xFF, 0xFF, 0x00)))
                    using (var warnBrush = new SolidBrush(Color.FromArgb(0xFF, 0xF2, 0xCC)))
                    using (var mutedBrush = new SolidBrush(Color.FromArgb(0x52, 0x52, 0x5B)))
                    using (var borderPen = new Pen(Color.FromArgb(0x22, 0x22, 0x22), 2f))
                    using (var gridPen = new Pen(Color.FromArgb(0xB8, 0xBC, 0xC4), 1f))
                    using (var arrowPen = new Pen(Color.FromArgb(0xE0, 0x00, 0x00), 2.4f))
                    using (var dotBrush = new SolidBrush(Color.FromArgb(0xE0, 0x00, 0x00)))
                    using (var cap = new AdjustableArrowCap(5.5f, 6.5f, true)) {
                        arrowPen.CustomEndCap = cap;

                        g.FillRectangle(Brushes.White, ox, oy, drawW, drawH);
                        g.FillRectangle(yellowBrush, imgColL, oy, imgColR - imgColL, hdrH);
                        g.DrawRectangle(gridPen, ox, oy, drawW, hdrH);
                        g.DrawLine(gridPen, col1, oy, col1, oy + hdrH);
                        g.DrawLine(gridPen, col2, oy, col2, oy + hdrH);
                        g.DrawLine(gridPen, col10, oy, col10, oy + hdrH);
                        g.DrawLine(gridPen, col11, oy, col11, oy + hdrH);
                        g.DrawRectangle(borderPen, imgColL, oy, imgColR - imgColL, hdrH);

                        string projCode = project == null ? "" : (project.ProjectCode ?? "").Trim();
                        string sta = project == null ? "" : (!string.IsNullOrWhiteSpace(project.StationCode) ? project.StationCode.Trim() : (project.NumberPrefix ?? "").Trim());
                        string lineCode = !string.IsNullOrWhiteSpace(page.LineCode) ? page.LineCode.Trim() : (project == null ? "" : (project.LineCode ?? "").Trim());
                        string pageName = string.IsNullOrWhiteSpace(page.Name) ? "总图" : page.Name.Trim();
                        string titleInfo = "插图区域  |  "
                            + (projCode.Length > 0 ? projCode + " · " : "")
                            + (sta.Length > 0 ? sta + " · " : "")
                            + (lineCode.Length > 0 ? lineCode + " · " : "")
                            + pageName;

                        float hdrPx = Math.Max(11f, Math.Min(18f, hdrH * 0.34f));
                        using (var hdrFont = new Font("Microsoft YaHei UI", hdrPx, FontStyle.Bold, GraphicsUnit.Pixel)) {
                            g.DrawString(titleInfo, hdrFont, Brushes.Black, new RectangleF(imgColL, oy, imgColR - imgColL, hdrH), sfCenter);
                            g.DrawString("名称/描述", hdrFont, Brushes.Black, new RectangleF(col0, oy, col1 - col0, hdrH), sfCenter);
                            g.DrawString("IO点位", hdrFont, Brushes.Black, new RectangleF(col1, oy, col2 - col1, hdrH), sfCenter);
                            g.DrawString("SK编号", hdrFont, Brushes.Black, new RectangleF(col2, oy, imgColL - col2, hdrH), sfCenter);
                            g.DrawString("SK编号", hdrFont, Brushes.Black, new RectangleF(imgColR, oy, col10 - imgColR, hdrH), sfCenter);
                            g.DrawString("IO点位", hdrFont, Brushes.Black, new RectangleF(col10, oy, col11 - col10, hdrH), sfCenter);
                            g.DrawString("名称/描述", hdrFont, Brushes.Black, new RectangleF(col11, oy, col12 - col11, hdrH), sfCenter);
                        }

                        float ix = ox + plan.ImageLeftEmu * scale;
                        float iy = oy + plan.ImageTopEmu * scale;
                        float iw = plan.ImageWidthEmu * scale;
                        float ih = plan.ImageHeightEmu * scale;
                        if (srcImg != null) {
                            g.DrawImage(srcImg, ix, iy, iw, ih);
                        } else {
                            g.FillRectangle(Brushes.WhiteSmoke, ix, iy, iw, ih);
                        }
                        g.DrawRectangle(borderPen, imgColL, oy + hdrH, imgColR - imgColL, drawH - hdrH);

                        float rowPx = LineupCadLayout.RowHeightEmu(3) * scale;
                        float fontPx = Math.Max(9f, Math.Min(15f, rowPx * 0.72f));
                        using (var rowFont = new Font("Microsoft YaHei UI", fontPx, FontStyle.Regular, GraphicsUnit.Pixel))
                        using (var numFont = new Font("Microsoft YaHei UI", fontPx, FontStyle.Bold, GraphicsUnit.Pixel)) {
                            foreach (var co in plan.Callouts) {
                                int rowOff = co.ExcelRow - plan.StartRow;
                                float ry = oy + LineupCadLayout.RowTopEmu(rowOff) * scale;
                                float rh = LineupCadLayout.RowHeightEmu(rowOff) * scale;

                                string tagPart = string.IsNullOrWhiteSpace(co.Tag) ? "" : " [" + co.Tag.Trim() + "]";
                                string descText = (co.Description ?? "") + tagPart;
                                string ioText = co.Address ?? "";
                                string numText = co.Number ?? "";

                                if (co.Side == "left") {
                                    var rDesc = new RectangleF(col0, ry, col1 - col0, rh);
                                    var rIo = new RectangleF(col1, ry, col2 - col1, rh);
                                    var rNum = new RectangleF(col2, ry, imgColL - col2, rh);
                                    g.FillRectangle(Brushes.White, rDesc);
                                    g.FillRectangle(Brushes.White, rIo);
                                    g.FillRectangle(co.HasArrow ? Brushes.White : warnBrush, rNum);
                                    g.DrawRectangle(gridPen, rDesc.X, rDesc.Y, rDesc.Width, rDesc.Height);
                                    g.DrawRectangle(gridPen, rIo.X, rIo.Y, rIo.Width, rIo.Height);
                                    g.DrawRectangle(gridPen, rNum.X, rNum.Y, rNum.Width, rNum.Height);
                                    if (descText.Length > 0) g.DrawString(descText, rowFont, Brushes.Black, RectangleF.Inflate(rDesc, -5, 0), sfLeft);
                                    if (ioText.Length > 0) g.DrawString(ioText, rowFont, mutedBrush, RectangleF.Inflate(rIo, -4, 0), sfCenter);
                                    if (numText.Length > 0) g.DrawString(numText, numFont, Brushes.Black, RectangleF.Inflate(rNum, -5, 0), sfLeft);
                                } else {
                                    var rNum = new RectangleF(imgColR, ry, col10 - imgColR, rh);
                                    var rIo = new RectangleF(col10, ry, col11 - col10, rh);
                                    var rDesc = new RectangleF(col11, ry, col12 - col11, rh);
                                    g.FillRectangle(co.HasArrow ? Brushes.White : warnBrush, rNum);
                                    g.FillRectangle(Brushes.White, rIo);
                                    g.FillRectangle(Brushes.White, rDesc);
                                    g.DrawRectangle(gridPen, rNum.X, rNum.Y, rNum.Width, rNum.Height);
                                    g.DrawRectangle(gridPen, rIo.X, rIo.Y, rIo.Width, rIo.Height);
                                    g.DrawRectangle(gridPen, rDesc.X, rDesc.Y, rDesc.Width, rDesc.Height);
                                    if (numText.Length > 0) g.DrawString(numText, numFont, Brushes.Black, RectangleF.Inflate(rNum, -5, 0), sfRight);
                                    if (ioText.Length > 0) g.DrawString(ioText, rowFont, mutedBrush, RectangleF.Inflate(rIo, -4, 0), sfCenter);
                                    if (descText.Length > 0) g.DrawString(descText, rowFont, Brushes.Black, RectangleF.Inflate(rDesc, -5, 0), sfRight);
                                }

                                if (co.HasArrow) {
                                    float sx = ox + co.StartX * scale;
                                    float sy = oy + co.StartY * scale;
                                    float ex = ox + co.EndX * scale;
                                    float ey = oy + co.EndY * scale;
                                    g.DrawLine(arrowPen, sx, sy, ex, ey);
                                    g.FillEllipse(dotBrush, sx - 3.5f, sy - 3.5f, 7f, 7f);
                                }
                            }
                        }
                    }
                }
                return bmp;
            } finally {
                if (srcImg != null) srcImg.Dispose();
            }
        }

        public static List<string> ExportAllPagesPng(LineupProject project, string outputDir, int targetWidthPx = 2200, string assetsDirOverride = null) {
            if (project == null || project.CadPages == null || project.CadPages.Count == 0)
                throw new InvalidOperationException("当前没有可导出的 CAD 位置图页。");
            Directory.CreateDirectory(outputDir);
            var files = new List<string>();
            var invalid = new HashSet<char>(Path.GetInvalidFileNameChars());
            for (int i = 0; i < project.CadPages.Count; i++) {
                var pg = project.CadPages[i];
                string rawName = string.IsNullOrWhiteSpace(pg.Name) ? ("图页" + (i + 1)) : pg.Name.Trim();
                var cleanChars = rawName.Select(c => invalid.Contains(c) ? '_' : c).ToArray();
                string safe = new string(cleanChars).Trim();
                if (safe.Length == 0) safe = "图页" + (i + 1);
                string fileName = (i + 1).ToString("D2") + "-" + safe + ".png";
                string fullPath = Path.Combine(outputDir, fileName);
                using (var bmp = RenderPage(project, pg, targetWidthPx, assetsDirOverride)) {
                    bmp.Save(fullPath, ImageFormat.Png);
                }
                files.Add(fullPath);
            }
            return files;
        }
    }
}
