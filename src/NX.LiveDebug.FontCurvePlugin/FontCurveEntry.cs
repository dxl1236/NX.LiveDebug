using System;
using System.Globalization;
using System.Text;
using NX.LiveDebug.Contracts;
using NXOpen;
using NXOpen.Features;
using NXOpen.GeometricUtilities;
using NXOpen.UF;

namespace NX.LiveDebug.FontCurvePlugin
{
    /// <summary>
    /// Creates an NX text feature on the largest planar face of the largest solid.
    /// NX's text feature owns the generated outline curves (11 entities for the test text).
    /// Modes: probe (default, read-only) / create (requires confirm=true).
    /// </summary>
    public static class FontCurveEntry
    {
        /// <summary>
        /// NX 原生 Ctrl+U 入口：默认只读探查，并把结果写到 NX 信息窗口，直接加载立即可见。
        /// 创建文字属于模型修改，必须由 LiveDebug 显式传 mode=create + confirm=true。
        /// </summary>
        public static void Main(string[] args)
        {
            ShowProbe("{\"mode\":\"probe\"}");
        }

        public static string ShowProbe(string jsonContext)
        {
            string context = string.IsNullOrEmpty(jsonContext)
                ? "{\"mode\":\"probe\"}"
                : jsonContext;
            string result = Run(context);

            Session session = Session.GetSession();
            session.LogFile.WriteLine("NX.LiveDebug.FontCurvePlugin.ShowProbe: " + result);

            try
            {
                ListingWindow lw = session.ListingWindow;
                if (!lw.IsOpen) lw.Open();
                lw.WriteLine("=== NX.LiveDebug FontCurvePlugin 加载成功（只读探查） ===");
                WriteWrapped(lw, "探查结果: " + result);
                lw.WriteLine("创建文字请用 LiveDebug exec/verify，context={\"mode\":\"create\",\"confirm\":\"true\"}");
                lw.Close();
            }
            catch (Exception ex)
            {
                session.LogFile.WriteLine("NX.LiveDebug.FontCurvePlugin.ListingWindow failed: " + ex);
            }
            return result;
        }

        public static string Run(string jsonContext)
        {
            string mode = (Read(jsonContext, "mode", "probe") ?? "probe").ToLowerInvariant();
            bool confirm = string.Equals(Read(jsonContext, "confirm", "false"), "true", StringComparison.OrdinalIgnoreCase);
            string text = Read(jsonContext, "text", "");
            if (string.IsNullOrEmpty(text)) text = "NX AI 2026";

            try
            {
                if (mode != "probe" && mode != "create")
                    return Error("不支持的 mode: " + mode + "（仅支持 probe / create）");
                if (mode == "create" && !confirm)
                    return Error("创建文字会修改模型，请显式传 mode=create 且 confirm=true");

                Session session = Session.GetSession();
                Part part = session.Parts.Work;
                if (part == null) return Error("没有工作部件");

                Body body = LargestSolid(part);
                if (body == null) return Error("当前工作部件没有实体");

                FaceInfo info = FindLargestPlanarFace(body);
                if (info == null) return Error("最大实体没有可用的平面及直线边");

                bool chinese = ContainsCjk(text);
                // NX 12 text-feature commit rejects .ttc font collections (SimSun / Microsoft YaHei
                // fail with "找不到指定的字体"); single-file TTF fonts such as SimSun-ExtB work.
                string font = Read(jsonContext, "font", chinese ? "SimSun-ExtB" : "Arial");

                // Measure natural text metrics with a transient builder (no model change),
                // so probe and create agree on the planned size and aspect ratio.
                double[] natural = MeasureText(part, text, font, chinese);
                double aspect = natural[0] / Math.Max(1e-9, natural[1]); // width per unit height
                double targetWidth = info.EdgeLength * 0.80;
                double height = Math.Min(info.Height * 0.35, targetWidth / Math.Max(1e-9, aspect));
                if (height <= 0.01) return Error("最大面尺寸不足以放置文本");
                double plannedWidth = aspect * height;

                AgentTrace.Emit("font-curve", "placement-selected",
                    "text", text, "faceTag", info.Face.Tag.ToString(),
                    "faceArea", F(info.Area), "baselineLength", F(info.EdgeLength),
                    "faceHeight", F(info.Height), "height", F(height),
                    "plannedWidth", F(plannedWidth), "font", font);

                if (mode == "probe")
                    return Result(mode, text, info, height, plannedWidth, 0, false, "0", true, null);

                // Build the placement frame on the midpoint of the longest straight edge.
                // The vertical axis points into the face bounds center; the origin is nudged
                // slightly inward so the outermost stroke does not cross the boundary edge.
                double x = info.EdgeEnd.X - info.EdgeStart.X;
                double y = info.EdgeEnd.Y - info.EdgeStart.Y;
                double z = info.EdgeEnd.Z - info.EdgeStart.Z;
                Normalize(ref x, ref y, ref z);
                Point3d origin = Mid(info.EdgeStart, info.EdgeEnd);
                double ix = info.CenterX - origin.X, iy = info.CenterY - origin.Y, iz = info.CenterZ - origin.Z;
                double along = ix * x + iy * y + iz * z;
                ix -= along * x; iy -= along * y; iz -= along * z;
                if (ix * ix + iy * iy + iz * iz < 1e-12)
                {
                    double[] normal = info.Normal;
                    ix = normal[1] * z - normal[2] * y;
                    iy = normal[2] * x - normal[0] * z;
                    iz = normal[0] * y - normal[1] * x;
                }
                Normalize(ref ix, ref iy, ref iz);
                origin = new Point3d(origin.X + ix * height * 0.10,
                    origin.Y + iy * height * 0.10, origin.Z + iz * height * 0.10);

                TextBuilder builder = part.Features.CreateTextBuilder(null);
                CartesianCoordinateSystem frame = null;
                try
                {
                    builder.Type = TextBuilder.Types.Planar;
                    builder.TextString = text;
                    builder.SelectFont(font, chinese
                        ? TextBuilder.ScriptOptions.Gb2312
                        : TextBuilder.ScriptOptions.Western);
                    builder.FontStyle = TextBuilder.FontStyleOptions.Regular;
                    builder.CanJoinCurves = true;

                    // The undo mark must exist BEFORE any persistent object is created
                    // (frame CSYS included), otherwise undo leaves a stray coordinate system.
                    session.SetUndoMark(Session.MarkVisibility.Visible, "NXLiveDebug_FontCurves");

                    frame = part.CoordinateSystems.CreateCoordinateSystem(
                        origin, new Vector3d(x, y, z), new Vector3d(ix, iy, iz));
                    AgentTrace.Emit("font-curve", "frame-created", "frameTag", frame.Tag.ToString());
                    builder.PlanarFrame.CoordinateSystem = frame;
                    builder.PlanarFrame.UpdateOnCoordinateSystem();
                    builder.PlanarFrame.AnchorLocation = RectangularFrameBuilder.AnchorLocationType.BottomCenter;
                    builder.PlanarFrame.Height.Value = height;
                    // WScale is a percentage of the natural width (100 = unstretched) and setting it
                    // after the height refreshes PlanarFrame.Length; without this the frame keeps
                    // the stale width measured at the default height and the committed text is squashed.
                    builder.PlanarFrame.WScale = 100.0;

                    NXObject committed = builder.Commit();
                    Feature feature = committed as Feature;
                    int curveCount = 0;
                    double[] bounds = null;
                    if (feature != null)
                    {
                        NXObject[] entities = feature.GetEntities();
                        curveCount = entities == null ? 0 : entities.Length;
                        bounds = EntityBounds(entities);
                    }
                    bool inside = bounds == null || IsInsideFace(info, bounds);
                    AgentTrace.Emit("font-curve", "text-created",
                        "featureTag", committed.Tag.ToString(), "curveCount", curveCount.ToString(),
                        "insideFace", inside.ToString());
                    return Result(mode, text, info, height, plannedWidth, curveCount, true,
                        committed.Tag.ToString(), inside, bounds);
                }
                catch
                {
                    // Roll back to the visible mark created above; only the frame exists past it.
                    if (frame != null)
                    {
                        try { session.UndoToLastVisibleMark(); } catch (Exception) { }
                    }
                    throw;
                }
                finally
                {
                    builder.Destroy();
                }
            }
            catch (Exception ex)
            {
                AgentTrace.Emit("font-curve", "error", "type", ex.GetType().Name, "message", ex.Message);
                return Error(ex.GetType().Name + ": " + ex.Message);
            }
        }

        public static int GetUnloadOption(string arg)
        {
            return (int)Session.LibraryUnloadOption.Immediately;
        }

        private sealed class FaceInfo
        {
            public Face Face;
            public Edge Edge;
            public Point3d EdgeStart;
            public Point3d EdgeEnd;
            public double Area;
            public double EdgeLength;
            public double Width;
            public double Height;
            public double Ux, Uy, Uz;
            public double Vx, Vy, Vz;
            public double Umin, Umax, Vmin, Vmax;
            public double CenterX, CenterY, CenterZ;
            public double[] Normal;
        }

        /// <summary>
        /// Returns { naturalLength, naturalHeight } at the builder's default frame size.
        /// The builder is transient and destroyed immediately; no model object is created.
        /// </summary>
        private static double[] MeasureText(Part part, string text, string font, bool chinese)
        {
            TextBuilder builder = part.Features.CreateTextBuilder(null);
            try
            {
                builder.Type = TextBuilder.Types.Planar;
                builder.TextString = text;
                builder.SelectFont(font, chinese
                    ? TextBuilder.ScriptOptions.Gb2312
                    : TextBuilder.ScriptOptions.Western);
                double length = builder.PlanarFrame.Length.Value;
                double height = builder.PlanarFrame.Height.Value;
                if (length <= 1e-9 || height <= 1e-9) throw new InvalidOperationException("无法测量文字尺寸");
                return new double[] { length, height };
            }
            finally
            {
                builder.Destroy();
            }
        }

        private static Body LargestSolid(Part part)
        {
            Body best = null;
            double bestVolume = -1.0;
            foreach (Body body in part.Bodies.ToArray())
            {
                if (!body.IsSolidBody) continue;
                double volume = 0.0;
                try
                {
                    double[] mass = new double[47];
                    double[] moments = new double[13];
                    UFSession.GetUFSession().Modl.AskMassProps3d(
                        new Tag[] { body.Tag }, 1, 1, 3, 1.0, 1, mass, moments, new double[13]);
                    volume = mass[1];
                }
                catch { volume = body.GetFaces().Length; }
                if (volume > bestVolume) { best = body; bestVolume = volume; }
            }
            return best;
        }

        private static FaceInfo FindLargestPlanarFace(Body body)
        {
            FaceInfo best = null;
            foreach (Face face in body.GetFaces())
            {
                if (face.SolidFaceType != Face.FaceType.Planar) continue;

                Edge candidate = null;
                double longest = -1.0;
                Point3d a = new Point3d(), b = new Point3d();
                foreach (Edge e in face.GetEdges())
                {
                    if (e.SolidEdgeType != Edge.EdgeType.Linear) continue;
                    double length = e.GetLength();
                    if (length > longest) { longest = length; candidate = e; e.GetVertices(out a, out b); }
                }
                if (candidate == null) continue;

                double[] normal = FaceNormal(face);
                double ux = Math.Abs(normal[0]) < 0.8 ? 1.0 : 0.0;
                double uy = Math.Abs(normal[0]) < 0.8 ? 0.0 : 1.0;
                double uz = 0.0;
                double dot = ux * normal[0] + uy * normal[1] + uz * normal[2];
                ux -= dot * normal[0]; uy -= dot * normal[1]; uz -= dot * normal[2];
                Normalize(ref ux, ref uy, ref uz);
                double vx = normal[1] * uz - normal[2] * uy;
                double vy = normal[2] * ux - normal[0] * uz;
                double vz = normal[0] * uy - normal[1] * ux;

                double umin = double.MaxValue, umax = double.MinValue;
                double vmin = double.MaxValue, vmax = double.MinValue;
                double cx = 0.0, cy = 0.0, cz = 0.0;
                int count = 0;
                foreach (Edge e in face.GetEdges())
                {
                    Point3d p1, p2;
                    e.GetVertices(out p1, out p2);
                    Include(p1, ux, uy, uz, vx, vy, vz, ref umin, ref umax, ref vmin, ref vmax);
                    Include(p2, ux, uy, uz, vx, vy, vz, ref umin, ref umax, ref vmin, ref vmax);
                    cx += p1.X + p2.X; cy += p1.Y + p2.Y; cz += p1.Z + p2.Z;
                    count += 2;
                }
                double bboxArea = (umax - umin) * (vmax - vmin);
                double area = FaceArea(face, bboxArea);
                if (best == null || area > best.Area)
                {
                    best = new FaceInfo();
                    best.Face = face;
                    best.Edge = candidate;
                    best.EdgeStart = a;
                    best.EdgeEnd = b;
                    best.Area = area;
                    best.EdgeLength = longest;
                    best.Width = Math.Max(umax - umin, vmax - vmin);
                    best.Height = Math.Min(umax - umin, vmax - vmin);
                    best.Ux = ux; best.Uy = uy; best.Uz = uz;
                    best.Vx = vx; best.Vy = vy; best.Vz = vz;
                    best.Umin = umin; best.Umax = umax; best.Vmin = vmin; best.Vmax = vmax;
                    if (count > 0) { best.CenterX = cx / count; best.CenterY = cy / count; best.CenterZ = cz / count; }
                    best.Normal = normal;
                }
            }
            return best;
        }

        private static double FaceArea(Face face, double fallback)
        {
            try
            {
                double[] mass = new double[47];
                double[] stats = new double[13];
                UFSession.GetUFSession().Modl.AskMassProps3d(
                    new Tag[] { face.Tag }, 1, 2, 3, 1.0, 1, mass, stats, new double[13]);
                if (mass[0] > 0.0 && mass[0] < 1e14) return mass[0];
            }
            catch (Exception) { }
            return fallback;
        }

        private static double[] EntityBounds(NXObject[] entities)
        {
            if (entities == null || entities.Length == 0) return null;
            double[] all = new double[] { double.MaxValue, double.MaxValue, double.MaxValue,
                double.MinValue, double.MinValue, double.MinValue };
            bool any = false;
            foreach (NXObject entity in entities)
            {
                try
                {
                    double[] bb = new double[6];
                    UFSession.GetUFSession().Modl.AskBoundingBox(entity.Tag, bb);
                    for (int i = 0; i < 3; i++)
                    {
                        if (bb[i] < all[i]) all[i] = bb[i];
                        if (bb[i + 3] > all[i + 3]) all[i + 3] = bb[i + 3];
                    }
                    any = true;
                }
                catch (Exception) { }
            }
            return any ? all : null;
        }

        private static bool IsInsideFace(FaceInfo info, double[] bounds)
        {
            double umin = double.MaxValue, umax = double.MinValue;
            double vmin = double.MaxValue, vmax = double.MinValue;
            double[] xs = new double[] { bounds[0], bounds[3] };
            double[] ys = new double[] { bounds[1], bounds[4] };
            double[] zs = new double[] { bounds[2], bounds[5] };
            for (int ix = 0; ix < 2; ix++)
                for (int iy = 0; iy < 2; iy++)
                    for (int iz = 0; iz < 2; iz++)
                    {
                        double u = xs[ix] * info.Ux + ys[iy] * info.Uy + zs[iz] * info.Uz;
                        double v = xs[ix] * info.Vx + ys[iy] * info.Vy + zs[iz] * info.Vz;
                        if (u < umin) umin = u;
                        if (u > umax) umax = u;
                        if (v < vmin) vmin = v;
                        if (v > vmax) vmax = v;
                    }
            double tol = 0.01 * Math.Max(info.Width, info.Height) + 0.5;
            return umin >= info.Umin - tol && umax <= info.Umax + tol
                && vmin >= info.Vmin - tol && vmax <= info.Vmax + tol;
        }

        private static bool ContainsCjk(string text)
        {
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (ch >= 0x4E00 && ch <= 0x9FFF) return true;
            }
            return false;
        }

        private static double[] FaceNormal(Face face)
        {
            double[] point = new double[3], direction = new double[3], box = new double[6];
            int type = 0, normalDirection = 0;
            double radius = 0.0, radiusData = 0.0;
            UFSession.GetUFSession().Modl.AskFaceData(face.Tag, out type, point, direction, box,
                out radius, out radiusData, out normalDirection);
            double sign = normalDirection < 0 ? -1.0 : 1.0;
            return new double[] { direction[0] * sign, direction[1] * sign, direction[2] * sign };
        }

        private static void Include(Point3d p, double ux, double uy, double uz,
            double vx, double vy, double vz, ref double umin, ref double umax, ref double vmin, ref double vmax)
        {
            double u = p.X * ux + p.Y * uy + p.Z * uz;
            double v = p.X * vx + p.Y * vy + p.Z * vz;
            if (u < umin) umin = u;
            if (u > umax) umax = u;
            if (v < vmin) vmin = v;
            if (v > vmax) vmax = v;
        }

        private static void Normalize(ref double x, ref double y, ref double z)
        {
            double d = Math.Sqrt(x * x + y * y + z * z);
            if (d < 1e-12) throw new InvalidOperationException("方向向量无效");
            x /= d; y /= d; z /= d;
        }

        private static Point3d Mid(Point3d a, Point3d b)
        {
            return new Point3d((a.X + b.X) / 2.0, (a.Y + b.Y) / 2.0, (a.Z + b.Z) / 2.0);
        }

        private static string Read(string json, string key, string fallback)
        {
            if (string.IsNullOrEmpty(json)) return fallback;
            string token = "\"" + key + "\"";
            int i = json.IndexOf(token, StringComparison.OrdinalIgnoreCase);
            if (i < 0) return fallback;
            i = json.IndexOf(':', i + token.Length);
            if (i < 0) return fallback;
            int c = i + 1;
            while (c < json.Length && char.IsWhiteSpace(json[c])) c++;
            if (c < json.Length && json[c] == '"')
            {
                StringBuilder sb = new StringBuilder();
                for (int p = c + 1; p < json.Length; p++)
                {
                    char ch = json[p];
                    if (ch == '\\' && p + 1 < json.Length)
                    {
                        char next = json[++p];
                        if (next == 'n') sb.Append('\n');
                        else if (next == 'r') sb.Append('\r');
                        else if (next == 't') sb.Append('\t');
                        else if (next == 'u' && p + 4 < json.Length)
                        {
                            int code;
                            if (int.TryParse(json.Substring(p + 1, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
                            {
                                sb.Append((char)code);
                                p += 4;
                            }
                        }
                        else sb.Append(next);
                    }
                    else if (ch == '"') break;
                    else sb.Append(ch);
                }
                return sb.ToString();
            }
            int end = json.IndexOf(',', c);
            if (end < 0) end = json.IndexOf('}', c);
            if (end < 0) end = json.Length;
            return json.Substring(c, end - c).Trim();
        }

        private static string Q(string s)
        {
            if (s == null) return "null";
            return "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"")
                .Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t") + "\"";
        }

        private static string F(double v)
        {
            return v.ToString("0.###", CultureInfo.InvariantCulture);
        }

        private static string Result(string mode, string text, FaceInfo info, double height,
            double plannedWidth, int curves, bool created, string featureTag, bool insideFace, double[] bounds)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("{\"success\":true");
            sb.Append(",\"mode\":").Append(Q(mode));
            sb.Append(",\"text\":").Append(Q(text));
            sb.Append(",\"faceTag\":").Append(info.Face.Tag);
            sb.Append(",\"faceArea\":").Append(F(info.Area));
            sb.Append(",\"baselineLength\":").Append(F(info.EdgeLength));
            sb.Append(",\"textHeight\":").Append(F(height));
            sb.Append(",\"plannedWidth\":").Append(F(plannedWidth));
            sb.Append(",\"curveCount\":").Append(curves);
            sb.Append(",\"featureTag\":").Append(featureTag);
            sb.Append(",\"created\":").Append(created ? "true" : "false");
            sb.Append(",\"insideFace\":").Append(insideFace ? "true" : "false");
            if (bounds != null)
            {
                sb.Append(",\"bounds\":[");
                for (int i = 0; i < 6; i++)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append(F(bounds[i]));
                }
                sb.Append("]");
            }
            sb.Append("}");
            return sb.ToString();
        }

        private static string Error(string message)
        {
            return "{\"success\":false,\"error\":" + Q(message) + "}";
        }

        private static void WriteWrapped(ListingWindow lw, string text)
        {
            const int max = 120; // NX ListingWindow.WriteLine 单行上限 132 字符
            if (string.IsNullOrEmpty(text)) return;
            for (int i = 0; i < text.Length; i += max)
                lw.WriteLine(text.Substring(i, Math.Min(max, text.Length - i)));
        }
    }
}
