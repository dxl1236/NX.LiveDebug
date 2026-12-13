using System;
using System.Reflection;
using NX.LiveDebug.Contracts;
using NXOpen;
using NXOpen.UF;

namespace NX.LiveDebug.Agent
{
    /// <summary>
    /// 模型状态读取。所有方法都假定运行于 NX UI 主线程，
    /// 仅使用在本机 NX12.0.2 的 NXOpen.xml 中核实存在的成员。
    /// 反射成员均做静态缓存，避免每次快照重复反射及循环内 Invoke 开销。
    /// </summary>
    public static class ModelInspector
    {
        private delegate void CycleObjsDelegate(Tag partTag, int type, ref Tag objTag);

        private static readonly PropertyInfo FeaturesProperty =
            typeof(Part).GetProperty("Features");

        private static readonly PropertyInfo IsSolidBodyProperty =
            typeof(Body).GetProperty("IsSolidBody");

        private static readonly PropertyInfo IsSheetBodyProperty =
            typeof(Body).GetProperty("IsSheetBody");

        private static readonly PropertyInfo PartTagProperty =
            typeof(Part).GetProperty("Tag");

        private static MethodInfo _featuresToArrayMethod;
        private static bool _featuresToArrayChecked;

        private static bool _cycleInitialized;
        private static int _ufAllTypes;
        private static CycleObjsDelegate _cycleObjsDelegate;

        public static ModelSnapshot Capture()
        {
            ModelSnapshot snapshot = new ModelSnapshot
            {
                Timestamp = DateTime.Now.ToString("o")
            };

            try
            {
                Session session = Session.GetSession();

                Part workPart = session.Parts.Work;

                if (workPart != null)
                {
                    snapshot.PartName = workPart.Leaf;
                    snapshot.PartFullPath = workPart.FullPath;

                    Body[] bodies = workPart.Bodies.ToArray();
                    snapshot.BodyCount = bodies.Length;

                    // Body 分类：IsSolidBody / IsSheetBody 在 NX12 XML 中确认存在
                    // （NX3.0 起，需 SOLIDS MODELING license）。反射安全读取，
                    // 逐 Body 判定，二者互斥，均失败时保持 0。
                    int solidCount = 0;
                    int sheetCount = 0;
                    for (int i = 0; i < bodies.Length; i++)
                    {
                        if (ReadBodyFlagSafe(bodies[i], IsSolidBodyProperty))
                            solidCount++;
                        else if (ReadBodyFlagSafe(bodies[i], IsSheetBodyProperty))
                            sheetCount++;
                    }
                    snapshot.SolidBodyCount = solidCount;
                    snapshot.SheetBodyCount = sheetCount;

                    // Feature 集合：并非所有 NX 版本 XML 都收录，反射安全读取。
                    snapshot.FeatureCount = ReadFeatureCountSafe(workPart);

                    // 对象总数：UF_obj CycleObjsInPart(partTag, UF_all_types, ref tag)
                    // 迭代计数。委托缓存加速，常量/成员缺失时安全返回 0。
                    snapshot.ObjectCount = ReadObjectCountSafe(workPart);
                }
            }
            catch (Exception ex)
            {
                AgentLog.Error("ModelInspector.Capture failed: " + ex);
                throw;
            }

            return snapshot;
        }

        public static NxResponseData GetStatus()
        {
            NxResponseData data = new NxResponseData();

            Session session = Session.GetSession();

            Part workPart = session.Parts.Work;
            if (workPart != null)
            {
                data.WorkPart = workPart.Leaf;
                data.WorkPartFullPath = workPart.FullPath;
                data.BodyCount = workPart.Bodies.ToArray().Length;
                data.FeatureCount = ReadFeatureCountSafe(workPart);
            }

            Part displayPart = session.Parts.Display;
            if (displayPart != null)
            {
                data.DisplayPart = displayPart.Leaf;
            }

            data.NxVersion = ReadNxVersionSafe();
            data.NxInstallPath = ReadNxInstallPathSafe();

            return data;
        }

        /// <summary>
        /// 撤销到最近一个可见撤销标记。用于测试后恢复用户模型。
        /// 必须在 NX UI 主线程调用。
        /// </summary>
        public static void UndoLastVisible()
        {
            Session session = Session.GetSession();
            session.UndoToLastVisibleMark();
        }

        private static int ReadFeatureCountSafe(Part part)
        {
            try
            {
                if (FeaturesProperty == null)
                    return 0;

                object collection = FeaturesProperty.GetValue(part, null);
                if (collection == null)
                    return 0;

                if (!_featuresToArrayChecked)
                {
                    _featuresToArrayMethod = collection.GetType().GetMethod(
                        "ToArray",
                        Type.EmptyTypes);
                    _featuresToArrayChecked = true;
                }

                if (_featuresToArrayMethod == null)
                    return 0;

                Array array = _featuresToArrayMethod.Invoke(collection, null) as Array;
                return array == null ? 0 : array.Length;
            }
            catch (Exception ex)
            {
                AgentLog.Info("FeatureCount unavailable: " + ex.Message);
                return 0;
            }
        }

        /// <summary>
        /// 使用缓存 PropertyInfo 读取 Body 的布尔标志（IsSolidBody / IsSheetBody）。
        /// 成员缺失或读取异常返回 false，绝不影响主流程。
        /// </summary>
        private static bool ReadBodyFlagSafe(Body body, PropertyInfo property)
        {
            try
            {
                if (body == null || property == null)
                    return false;

                object value = property.GetValue(body, null);
                return value is bool && (bool)value;
            }
            catch (Exception ex)
            {
                AgentLog.Info((property == null ? "BodyFlag" : property.Name) + " unavailable: " + ex.Message);
                return false;
            }
        }

        private static void EnsureCycleObjsDelegate()
        {
            if (_cycleInitialized)
                return;

            _cycleInitialized = true;

            try
            {
                Type ufSessionType = typeof(UFSession);
                MethodInfo getSession = ufSessionType.GetMethod(
                    "GetUFSession",
                    BindingFlags.Public | BindingFlags.Static,
                    null, Type.EmptyTypes, null);
                if (getSession == null)
                    return;

                object ufSession = getSession.Invoke(null, null);
                if (ufSession == null)
                    return;

                PropertyInfo objProperty = ufSessionType.GetProperty("Obj");
                if (objProperty == null)
                    return;

                object ufObj = objProperty.GetValue(ufSession, null);
                if (ufObj == null)
                    return;

                FieldInfo field = typeof(UFConstants).GetField(
                    "UF_all_types",
                    BindingFlags.Public | BindingFlags.Static);
                if (field == null)
                    return;

                _ufAllTypes = Convert.ToInt32(field.GetValue(null));

                MethodInfo cycle = ufObj.GetType().GetMethod(
                    "CycleObjsInPart",
                    new[]
                    {
                        typeof(Tag),
                        typeof(int),
                        typeof(Tag).MakeByRefType()
                    });
                if (cycle == null)
                    return;

                _cycleObjsDelegate = (CycleObjsDelegate)Delegate.CreateDelegate(
                    typeof(CycleObjsDelegate), ufObj, cycle);
            }
            catch (Exception ex)
            {
                AgentLog.Info("CycleObjsInPart init unavailable: " + ex.Message);
                _cycleObjsDelegate = null;
            }
        }

        /// <summary>
        /// 通过缓存的 CycleObjsInPart 委托迭代统计部件中全部 NXObject 数量。
        /// 任一环节缺失或异常时安全返回 0，不影响主流程。
        /// </summary>
        private static int ReadObjectCountSafe(Part part)
        {
            try
            {
                EnsureCycleObjsDelegate();
                if (_cycleObjsDelegate == null || PartTagProperty == null)
                    return 0;

                object partTagObj = PartTagProperty.GetValue(part, null);
                if (!(partTagObj is Tag))
                    return 0;

                Tag partTag = (Tag)partTagObj;
                Tag current = Tag.Null;

                int count = 0;
                const int MaxObjects = 1000000;
                while (count < MaxObjects)
                {
                    _cycleObjsDelegate(partTag, _ufAllTypes, ref current);
                    if (current == Tag.Null)
                        break;
                    count++;
                }

                return count;
            }
            catch (Exception ex)
            {
                AgentLog.Info("ObjectCount unavailable: " + ex.Message);
                return 0;
            }
        }

        /// <summary>
        /// NX 版本：从已加载 NXOpen 程序集版本推断，仅作指示值。
        /// </summary>
        private static string ReadNxVersionSafe()
        {
            try
            {
                return typeof(Session).Assembly.GetName().Version.ToString();
            }
            catch
            {
                return null;
            }
        }

        private static string ReadNxInstallPathSafe()
        {
            try
            {
                string location = typeof(Session).Assembly.Location;
                string managed = System.IO.Path.GetDirectoryName(location);
                string nxbin = System.IO.Path.GetDirectoryName(managed);
                return System.IO.Path.GetDirectoryName(nxbin);
            }
            catch
            {
                return null;
            }
        }
    }
}
