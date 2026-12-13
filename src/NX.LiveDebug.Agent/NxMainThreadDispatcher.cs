using System;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using NXOpen;
using NXOpen.UF;

namespace NX.LiveDebug.Agent
{
    public static class NxMainThreadDispatcher
    {
        private static Control _control;
        private static int _ownerThreadId;

        public static int OwnerThreadId
        {
            get { return _ownerThreadId; }
        }

        /// <summary>
        /// 必须在 NX 插件入口线程调用。
        /// </summary>
        public static void Initialize()
        {
            if (_control != null)
                return;

            _ownerThreadId = Thread.CurrentThread.ManagedThreadId;

            _control = new Control();

            // 强制创建窗口句柄。
            IntPtr handle = _control.Handle;

            AgentLog.Info(
                "Dispatcher initialized."
                + " ThreadId=" + _ownerThreadId
                + " Handle=" + handle);
        }

        /// <summary>
        /// 将任务投递到创建 Control 的线程。
        /// </summary>
        public static void Post(Action action)
        {
            if (action == null)
                throw new ArgumentNullException("action");

            Control control = _control;

            if (control == null)
                throw new InvalidOperationException(
                    "Dispatcher has not been initialized.");

            if (control.IsDisposed || !control.IsHandleCreated)
                throw new InvalidOperationException(
                    "Dispatcher control is unavailable.");

            control.BeginInvoke(new MethodInvoker(delegate
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    AgentLog.Error("Dispatch callback failed: " + ex);
                }
            }));
        }

        /// <summary>
        /// 在 NX UI 主线程同步执行带返回值的任务，并阻塞调用线程直到完成。
        /// 供 Named Pipe 请求-响应模式使用。
        /// 注意：NX 模态对话框期间可能阻塞，调用方需配合超时机制。
        /// </summary>
        public static T Invoke<T>(Func<T> func)
        {
            if (func == null)
                throw new ArgumentNullException("func");

            Control control = _control;

            if (control == null)
                throw new InvalidOperationException(
                    "Dispatcher has not been initialized.");

            if (control.IsDisposed || !control.IsHandleCreated)
                throw new InvalidOperationException(
                    "Dispatcher control is unavailable.");

            // 若已在主线程，直接执行，避免 Invoke 自锁。
            if (Thread.CurrentThread.ManagedThreadId == _ownerThreadId)
                return func();

            return (T)control.Invoke(new Func<T>(func));
        }

        /// <summary>
        /// 在 NX UI 主线程同步执行无返回值任务。
        /// </summary>
        public static void Invoke(Action action)
        {
            if (action == null)
                throw new ArgumentNullException("action");

            Invoke<object>(delegate
            {
                action();
                return null;
            });
        }

        public static void TestUfUiLock()
        {
            int threadId = Thread.CurrentThread.ManagedThreadId;

            UFSession ufSession = UFSession.GetUFSession();
            UFUi ufUi = ufSession.Ui;

            AgentLog.Info("========== UF UI LOCK TEST BEGIN ==========");
            AgentLog.Info("ThreadId=" + threadId);
            AgentLog.Info("SameThread=" + (threadId == _ownerThreadId));

            // 输出 NX12 中相关常量的实际数值
            LogUfConstants();

            int statusBefore = ufUi.AskLockStatus();

            AgentLog.Info("LockStatusBefore=" + statusBefore);

            int lockResult = -1;
            bool acquired = false;

            try
            {
                lockResult = ufUi.LockUgAccess(
                    UFConstants.UF_UI_FROM_CUSTOM);

                AgentLog.Info("LockUgAccess Result=" + lockResult);

                int lockSetValue = GetUfConstantValue("UF_UI_LOCK_SET");

                AgentLog.Info("UF_UI_LOCK_SET=" + lockSetValue);

                acquired = lockResult == lockSetValue;

                AgentLog.Info("LockAcquiredByThisTest=" + acquired);

                if (acquired)
                {
                    int statusLocked = ufUi.AskLockStatus();
                    AgentLog.Info("LockStatusAfterAcquire=" + statusLocked);
                }
            }
            catch (Exception ex)
            {
                AgentLog.Error("Lock operation exception: " + ex);
            }
            finally
            {
                if (acquired)
                {
                    try
                    {
                        int unlockResult = ufUi.UnlockUgAccess(
                            UFConstants.UF_UI_FROM_CUSTOM);

                        AgentLog.Info("UnlockUgAccess Result=" + unlockResult);
                    }
                    catch (Exception ex)
                    {
                        AgentLog.Error("Unlock operation exception: " + ex);
                    }
                }
                else
                {
                    AgentLog.Info("Unlock skipped: this test did not acquire the lock.");
                }
            }

            try
            {
                int statusAfter = ufUi.AskLockStatus();
                AgentLog.Info("LockStatusAfter=" + statusAfter);
            }
            catch (Exception ex)
            {
                AgentLog.Error("Final lock status query failed: " + ex);
            }

            AgentLog.Info("========== UF UI LOCK TEST END ==========");
        }

        private static void LogUfConstants()
        {
            string[] names =
            {
                "UF_UI_FROM_CUSTOM",
                "UF_UI_LOCK_SET",
                "UF_UI_LOCK_EXISTS",
                "UF_UI_LOCK_ERROR",
                "UF_UI_UNLOCK_SET",
                "UF_UI_NO_LOCK_EXISTED",
                "UF_UI_LOCK",
                "UF_UI_UNLOCK"
            };

            for (int i = 0; i < names.Length; i++)
            {
                try
                {
                    int value = GetUfConstantValue(names[i]);
                    AgentLog.Info(names[i] + "=" + value);
                }
                catch
                {
                    AgentLog.Info(names[i] + "=NOT_FOUND");
                }
            }
        }

        private static int GetUfConstantValue(string name)
        {
            FieldInfo field = typeof(UFConstants).GetField(
                name,
                BindingFlags.Public | BindingFlags.Static);

            if (field == null)
                throw new InvalidOperationException(
                    "UF constant not found: " + name);

            return Convert.ToInt32(field.GetValue(null));
        }

        /// <summary>
        /// 在调度线程中执行一次 NXOpen 只读测试。
        /// </summary>
        public static void TestNxOpen()
        {
            int currentThreadId = Thread.CurrentThread.ManagedThreadId;

            AgentLog.Info(
                "Callback executed."
                + " ThreadId=" + currentThreadId
                + " SameThread=" + (currentThreadId == _ownerThreadId));

            try
            {
                Session session = Session.GetSession();
                Part workPart = session.Parts.Work;

                string partName = workPart == null
                    ? "<null>"
                    : workPart.Leaf;

                AgentLog.Info("NXOpen read success. WorkPart=" + partName);
            }
            catch (Exception ex)
            {
                AgentLog.Error("NXOpen read failed: " + ex);
            }
        }
    }
}