using System;
using NXOpen;
using NXOpen.Features;
using NXOpen.UF;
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
    /// 选面算法：只遍历实体体的平面面（SolidFaceType==Planar，非平面面如
    /// Offset/Cylindrical 以及片体面不能作为简单孔放置面，直接跳过），
    /// 按边端点包围盒的三向投影最大面积找出最大平面面；再在该面的 UV 参数
    /// 范围采样并用 UF_MODL_ask_uv_points_containment 判定裁剪区内点，
    /// 取靠近裁剪区质心且与边界/内孔保持一格余量的有效内点作为打孔点
    /// （包围盒中心可能落在缺口/内孔中，不能直接用）。
    ///
    /// NX 12.0 API 均在本机 NXOpen.xml / NXOpen.UF.xml 核实：
    ///   Body.GetFaces() / Body.IsSolidBody / Face.GetEdges() / Edge.GetVertices(out Point3d, out Point3d)
    ///   UFSession.Modl.AskFaceUvMinmax / AskUvPointsContainment / AskFaceProps
    ///   FeatureCollection.CreateHoleFeatureBuilder(Feature)
    ///   HoleFeatureBuilder.SetSimpleHole(Point3d, bool, ISurface, string)
    ///   HoleFeatureBuilder.SetDepth(string) / SetDiameter(string) / Commit() / Destroy()
    ///   Session.SetUndoMark / UndoToLastVisibleMark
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
                int bestIndex = -1, faceCount = 0, planarCount = 0;
                Body[] bodies = part.Bodies.ToArray();
                for (int bi = 0; bi < bodies.Length; bi++)
                {
                    // 简单孔只能落在实体体上；片体/收敛体面会导致 "工具体完全在目标体外"。
                    if (!bodies[bi].IsSolidBody) continue;
                    Face[] faces = bodies[bi].GetFaces();
                    for (int fi = 0; fi < faces.Length; fi++)
                    {
                        faceCount++;
                        Face f = faces[fi];
                        if (f.SolidFaceType != Face.FaceType.Planar) continue;
                        planarCount++;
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

                if (best == null)
                    return Error("未找到任何平面面（共 " + faceCount + " 个面）");

                // 包围盒中心可能不在裁剪面内（面有缺口/内孔），需在面内重选有效点。
                UFSession uf = UFSession.GetUFSession();
                int insideCount = 0, sampleCount = 0;
                double ix = cx, iy = cy, iz = cz;
                bool foundInterior = FindInteriorPoint(uf, best, cx, cy, cz,
                    out ix, out iy, out iz, out insideCount, out sampleCount);
                if (!foundInterior)
                    return Error("无法在最大平面面内找到有效打孔点（共 " + faceCount + " 个面，平面 " + planarCount + " 个）");

                AgentTrace.Emit("hole", "max-face-selected",
                    "faceIndex", bestIndex.ToString(), "type", bestType,
                    "faceCount", faceCount.ToString(), "planarCount", planarCount.ToString(),
                    "approxArea", R(bestArea),
                    "bboxCenter", R(cx) + "," + R(cy) + "," + R(cz),
                    "center", R(ix) + "," + R(iy) + "," + R(iz),
                    "insideSamples", insideCount.ToString() + "/" + sampleCount.ToString());

                System.Text.StringBuilder json = new System.Text.StringBuilder();
                json.Append("{\"success\":true,\"mode\":").Append(Q(mode));
                json.Append(",\"faceIndex\":").Append(bestIndex);
                json.Append(",\"faceType\":").Append(Q(bestType));
                json.Append(",\"faceCount\":").Append(faceCount);
                json.Append(",\"planarCount\":").Append(planarCount);
                json.Append(",\"approxArea\":").Append(R(bestArea));
                json.Append(",\"center\":[").Append(R(ix)).Append(",").Append(R(iy)).Append(",").Append(R(iz)).Append("]");
                json.Append(",\"bboxCenter\":[").Append(R(cx)).Append(",").Append(R(cy)).Append(",").Append(R(cz)).Append("]");
                json.Append(",\"insideSamples\":").Append(insideCount);
                json.Append(",\"sampleCount\":").Append(sampleCount);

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
                    builder.SetSimpleHole(new Point3d(ix, iy, iz), false, (ISurface)best, diameter);
                    builder.SetDepth(depth);
                    builder.SetDiameter(diameter);
                    NXObject committed;
                    try
                    {
                        committed = builder.Commit();
                    }
                    catch
                    {
                        // 失败时 NX 可能已留下半成品特征/实体，按可见撤销标记回滚。
                        try { session.UndoToLastVisibleMark(); } catch (Exception) { }
                        throw;
                    }
                    Feature feature = committed as Feature;
                    int after = part.Features.ToArray().Length;

                    AgentTrace.Emit("hole", "punched",
                        "featureName", feature == null ? "<null>" : feature.Name,
                        "center", R(ix) + "," + R(iy) + "," + R(iz),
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

        /// <summary>
        /// 在平面面的 UV 参数范围内网格采样，用 UF_MODL_ask_uv_points_containment
        /// 判定采样点是否位于裁剪面内（status==1 为面内），挑选靠近面内采样质心
        /// 且周围一圈采样都在面内的有效内点（避开边界与内孔），再由 AskFaceProps
        /// 映射回 3D 坐标。失败时返回 false，由调用方报错。
        /// </summary>
        private static bool FindInteriorPoint(UFSession uf, Face face,
            double bboxX, double bboxY, double bboxZ,
            out double px, out double py, out double pz,
            out int insideCount, out int sampleCount)
        {
            px = bboxX; py = bboxY; pz = bboxZ;
            insideCount = 0; sampleCount = 0;
            const int N = 21;
            try
            {
                double[] uv = new double[4];
                uf.Modl.AskFaceUvMinmax(face.Tag, uv);
                double umin = Math.Min(uv[0], uv[1]);
                double umax = Math.Max(uv[0], uv[1]);
                double vmin = Math.Min(uv[2], uv[3]);
                double vmax = Math.Max(uv[2], uv[3]);
                if (umax <= umin || vmax <= vmin)
                    return false;

                bool[,] inside = new bool[N, N];
                double sumU = 0, sumV = 0;
                for (int i = 0; i < N; i++)
                {
                    for (int j = 0; j < N; j++)
                    {
                        // 取网格单元中心，避免正好落在边界上。
                        double u = umin + (umax - umin) * (i + 0.5) / N;
                        double v = vmin + (vmax - vmin) * (j + 0.5) / N;
                        double uu = u, vv = v;
                        int[] status = new int[1];
                        uf.Modl.AskUvPointsContainment(1, ref uu, ref vv, face.Tag, status);
                        sampleCount++;
                        if (status[0] == 1)
                        {
                            inside[i, j] = true;
                            insideCount++;
                            sumU += u;
                            sumV += v;
                        }
                    }
                }
                if (insideCount == 0)
                    return false;

                double mu = sumU / insideCount;
                double mv = sumV / insideCount;
                double bestU = 0, bestV = 0;
                bool picked = false;
                double bestDist = double.MaxValue;
                // 第一轮：要求 3x3 邻域全在面内（与边界/内孔保持至少一格余量）。
                for (int pass = 0; pass < 2 && !picked; pass++)
                {
                    for (int i = 0; i < N; i++)
                    {
                        for (int j = 0; j < N; j++)
                        {
                            if (!inside[i, j]) continue;
                            if (pass == 0)
                            {
                                bool margin = true;
                                for (int di = -1; di <= 1 && margin; di++)
                                {
                                    for (int dj = -1; dj <= 1; dj++)
                                    {
                                        int ni = i + di, nj = j + dj;
                                        if (ni < 0 || nj < 0 || ni >= N || nj >= N || !inside[ni, nj])
                                        {
                                            margin = false;
                                            break;
                                        }
                                    }
                                }
                                if (!margin) continue;
                            }
                            double u = umin + (umax - umin) * (i + 0.5) / N;
                            double v = vmin + (vmax - vmin) * (j + 0.5) / N;
                            double d = (u - mu) * (u - mu) + (v - mv) * (v - mv);
                            if (d < bestDist)
                            {
                                bestDist = d;
                                bestU = u;
                                bestV = v;
                                picked = true;
                            }
                        }
                    }
                }
                if (!picked)
                    return false;

                double[] parm = new double[2];
                parm[0] = bestU;
                parm[1] = bestV;
                double[] pt = new double[3];
                double[] u1 = new double[3], v1 = new double[3], u2 = new double[3], v2 = new double[3];
                double[] normal = new double[3], radii = new double[2];
                uf.Modl.AskFaceProps(face.Tag, parm, pt, u1, v1, u2, v2, normal, radii);
                px = pt[0]; py = pt[1]; pz = pt[2];
                return true;
            }
            catch (Exception ex)
            {
                AgentTrace.Emit("hole", "interior-point-error",
                    "type", ex.GetType().Name, "message", ex.Message);
                return false;
            }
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
