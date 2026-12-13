namespace NX.LiveDebug.PluginReloadProbe
{
    public static class PluginEntry
    {
        public static string Run(string jsonContext)
        {
#if PROBE_MARKER_V1
            return "{\"marker\":\"V1\"}";
#elif PROBE_MARKER_V2
            return "{\"marker\":\"V2\"}";
#else
            return "{\"marker\":\"PROBE_DEFAULT\"}";
#endif
        }
    }
}
