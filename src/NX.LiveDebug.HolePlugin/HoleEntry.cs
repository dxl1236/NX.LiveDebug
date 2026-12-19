using System;
using NXOpen;
using NXOpen.Features;
using NX.LiveDebug.Contracts;

namespace NX.LiveDebug.HolePlugin
{
    /// <summary>
    /// 在实体最大面的中心打一个简单孔。
    ///
    /// 统一入口：public static string Run(string jsonContext)
    ///   - mode=probe（默认）：只读探查，返回最大面索引/类型/近似面积/中心，不改模型。
    ///   - mode=punch 且 confirm=true：在最大面中心打孔（默认直径 5.0、深 10.0），
    ///     打孔前设可见撤销标记，验证后可用 nx_undo_last 恢复用户模型。
    ///
    /// 选面算法：遍历工作部件所有实体面，取每条边的两个端点求包围盒，
    /// 以三个投影面中的最大者作为该面的近似面积；面积最大的面即"最大面"，
    /// 其包围盒中心作为打孔中心。平面面（如本例 43x60 的大平面）该近似精确。
    ///
    /// NX 12.0 API 均在本机 NXOpen.xml 核实：
    ///   Body.GetFaces() / Face.GetEdges() / Edge.GetVertices(out Point3d, out Point3d)
    ///   FeatureCollection.CreateHoleFeatureBuilder(Feature)
    ///   HoleFeatureBuilder.SetSimpleHole(Point3d, bool, ISurface, string)
    ///   HoleFeatureBuilder.SetDepth(string) / SetDiameter(string) / Commit() / Destroy()
    /// </summary>
    public static class HoleEntry
    {
        public static string Run(string jsonContext)
        {
            string mode = Get(jsonContext, "mode", "probe");
            string confirm = Get(jsonContext, "confirm", "false");
            string diameter = Get(jsonContext, "diameter", "5.0");
            string depth = Get(jsonContext, "depth", "10.0");

            AgentTrace.Emit("hole", "enter",
                "mode", mode, "confirm", confirm,
                "diameter", diameter, "depth", depth,
                "capturing", AgentTrace.IsCapturing.ToString());

            try
            {
                Session session = Session.GetSession();
                Part part = session.Parts.Work;
                if (part == null)
                    return Error("没有工作部件");

                Face best = null;
                double bestArea = -1;
                double cx = 0, cy = 0, cz = 0;
                string bestType = "";
                int bestIndex = -1, faceCount = 0;
                Body[] bodies = part.Bodies.ToArray();
                for (int bi = 0; bi < bodies.Length; bi++)
                {
                    Face[] faces = bodies[bi].GetFaces();
                    for (int fi = 0; fi < faces.Length; fi++)
                    {
                        faceCount++;
                        Face f = faces[fi];
                        double xmin = double.MaxValue, ymin = double.MaxValue, zmin = double.MaxValue;
                        double xmax = double.MinValue, ymax = double.MinValue, zmax = double.MinValue;
                        Edge[] edges = f.GetEdges();
                        for (int ei = 0; ei < edges.Length; ei++)
                        {
                            Point3d p1, p2;
                            edges[ei].GetVertices(out p1, out p2);
                            Bnd(ref xmin, ref ymin, ref zmin, ref xmax, ref ymax, ref zmax, p1);
                            Bnd(ref xmin, ref ymin, ref zmin, ref xmax, ref ymax, ref zmax, p2);
                        }
                        if (xmax == double.MinValue) continue;
                        double dx = xmax - xmin, dy = ymax - ymin, dz = zmax - zmin;
                        double area = Math.Max(dx * dy, Math.Max(dy * dz, dx * dz));
                        if (area > bestArea)
                        {
                            bestArea = area;
                            best = f;
                            bestIndex = fi;
                            cx = (xmin + xmax) / 2.0;
                            cy = (ymin + ymax) / 2.0;
                            cz = (zmin + zmax) / 2.0;
                            bestType = f.SolidFaceType.ToString();
                        }
                    }
                }

                AgentTrace.Emit("hole", "max-face-selected",
                    "faceIndex", bestIndex.ToString(), "type", bestType,
                    "approxArea", R(bestArea),
                    "center", R(cx) + "," + R(cy) + "," + R(cz));

                if (best == null)
                    return Error("未找到任何面");

                System.Text.StringBuilder json = new System.Text.StringBuilder();
                json.Append("{\"success\":true,\"mode\":").Append(Q(mode));
                json.Append(",\"faceIndex\":").Append(bestIndex);
                json.Append(",\"faceType\":").Append(Q(bestType));
                json.Append(",\"faceCount\":").Append(faceCount);
                json.Append(",\"approxArea\":").Append(R(bestArea));
                json.Append(",\"center\":[").Append(R(cx)).Append(",").Append(R(cy)).Append(",").Append(R(cz)).Append("]");

                if (!string.Equals(mode, "punch", StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(confirm, "true", StringComparison.OrdinalIgnoreCase))
                {
                    return json.Append(",\"punched\":false}").ToString();
                }

                int before = part.Features.ToArray().Length;
                session.SetUndoMark(Session.MarkVisibility.Visible, "NXLiveDebug_MaxFaceHole");

                HoleFeatureBuilder builder = part.Features.CreateHoleFeatureBuilder(null);
                try
                {
                    builder.SetSimpleHole(new Point3d(cx, cy, cz), false, (ISurface)best, diameter);
                    builder.SetDepth(depth);
                    builder.SetDiameter(diameter);
                    NXObject committed = builder.Commit();
                    Feature feature = committed as Feature;
                    int after = part.Features.ToArray().Length;

                    AgentTrace.Emit("hole", "punched",
                        "featureName", feature == null ? "<null>" : feature.Name,
                        "featureCountBefore", before.ToString(),
                        "featureCountAfter", after.ToString(),
                        "diameter", diameter, "depth", depth);

                    json.Append(",\"punched\":true");
                    json.Append(",\"featureName\":").Append(Q(feature == null ? null : feature.Name));
                    json.Append(",\"featureCountBefore\":").Append(before);
                    json.Append(",\"featureCountAfter\":").Append(after);
                    json.Append(",\"holeDiameter\":").Append(Q(diameter));
                    json.Append(",\"holeDepth\":").Append(Q(depth));
                    json.Append("}");
                    return json.ToString();
                }
                finally
                {
                    builder.Destroy();
                }
            }
            catch (Exception ex)
            {
                Exception real = ex;
                if (ex is System.Reflection.TargetInvocationException && ex.InnerException != null)
                    real = ex.InnerException;
                ErrorInfo(real);
                return Error(real.Message, real.GetType().FullName);
            }
        }

        /// <summary>
        /// NX 原生 Ctrl+U 入口：默认只读探查，并把结果写到 NX 信息窗口（ListingWindow），
        /// 让直接加载时立即可见；不再只写隐藏的 LogFile。
        /// 打孔属于模型修改，必须由 LiveDebug 显式传 mode=punch + confirm=true 才执行。
        /// </summary>
        public static void Main(string[] args)
        {
            ShowProbe("{\"mode\":\"probe\"}");
        }

        /// <summary>
        /// 与 Main 共用的公开入口，便于通过 LiveDebug 反射调用以验证「可见输出」链路。
        /// </summary>
        public static string ShowProbe(string jsonContext)
        {
            string context = string.IsNullOrEmpty(jsonContext)
                ? "{\"mode\":\"probe\"}"
                : jsonContext;
            string result = Run(context);

            Session session = Session.GetSession();
            session.LogFile.WriteLine("NX.LiveDebug.HolePlugin.ShowProbe: " + result);

            try
            {
                ListingWindow lw = session.ListingWindow;
                if (!lw.IsOpen) lw.Open();
                lw.WriteLine("=== NX.LiveDebug HolePlugin 加载成功（只读探查） ===");
                WriteWrapped(lw, "结果: " + result);
                lw.WriteLine("打孔请用 LiveDebug exec/verify，context={\"mode\":\"punch\",\"confirm\":\"true\"}");
                lw.Close();
            }
            catch (Exception ex)
            {
                session.LogFile.WriteLine("NX.LiveDebug.HolePlugin.ListingWindow failed: " + ex);
            }

            return result;
        }

        public static int GetUnloadOption(string arg)
        {
            return (int)Session.LibraryUnloadOption.Immediately;
        }

        private static void ErrorInfo(Exception ex)
        {
            AgentTrace.Emit("hole", "error",
                "type", ex.GetType().FullName, "message", ex.Message);
        }

        private static void Bnd(ref double xmin, ref double ymin, ref double zmin,
            ref double xmax, ref double ymax, ref double zmax, Point3d p)
        {
            if (p.X < xmin) xmin = p.X;
            if (p.Y < ymin) ymin = p.Y;
            if (p.Z < zmin) zmin = p.Z;
            if (p.X > xmax) xmax = p.X;
            if (p.Y > ymax) ymax = p.Y;
            if (p.Z > zmax) zmax = p.Z;
        }

        private static void WriteWrapped(ListingWindow lw, string text)
        {
            const int max = 120; // NX ListingWindow.WriteLine 单行上限 132 字符
            if (string.IsNullOrEmpty(text)) return;
            for (int i = 0; i < text.Length; i += max)
                lw.WriteLine(text.Substring(i, Math.Min(max, text.Length - i)));
        }

        private static string R(double v)
        {
            return Math.Round(v, 3).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        private static string Q(string s)
        {
            if (s == null) return "null";
            return "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        }

        private static string Get(string json, string key, string def)
        {
            if (string.IsNullOrEmpty(json)) return def;
            string pat = "\"" + key + "\"";
            int i = json.IndexOf(pat, StringComparison.Ordinal);
            if (i < 0) return def;
            int c = json.IndexOf(':', i + pat.Length);
            if (c < 0) return def;
            int s = c + 1;
            while (s < json.Length && char.IsWhiteSpace(json[s])) s++;
            if (s >= json.Length) return def;
            if (json[s] == '"')
            {
                int e = json.IndexOf('"', s + 1);
                if (e < 0) return def;
                return json.Substring(s + 1, e - s - 1);
            }
            int cm = json.IndexOf(',', s);
            if (cm < 0) cm = json.Length;
            return json.Substring(s, cm - s).Trim();
        }

        private static string Error(string message)
        {
            return Error(message, null);
        }

        private static string Error(string message, string type)
        {
            System.Text.StringBuilder json = new System.Text.StringBuilder();
            json.Append("{\"success\":false,\"message\":").Append(Q(message));
            if (type != null) json.Append(",\"errorType\":").Append(Q(type));
            return json.Append("}").ToString();
        }
    }
}
