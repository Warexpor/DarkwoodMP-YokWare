namespace DWMPHorde
{
    /// <summary>
    /// YokWare Branch product identity. Path B ships the Horde remaster sync.
    /// Internal namespace remains DWMPHorde; BepInEx GUID is the public product id.
    /// </summary>
    public static class PluginInfo
    {
        public const string Guid = "com.yokware.branch";
        public const string Name = "YokWare Branch";
        /// <summary>
        /// Product version used by the build, release archives, multiplayer UI and handshake.
        /// </summary>
        public const string Version = "0.9.30-RO";
        /// <summary>Numeric version for loader registration and assembly identity.</summary>
        public const string LoaderVersion = "0.9.30";
        /// <summary>Full product label shown in UI banners, the multiplayer menu and log banners (already includes the product name).</summary>
        public const string DisplayVersion = Name + " " + Version + " / Path B";
        /// <summary>Horde wire protocol. Bumped whenever a wire format changes or a message id is added.</summary>
        public const int ProtocolVersion = 90;
        public const int DefaultPort = 7788;
        public const string Authors = "Warexpor & Yokyy";
        public const string Description = "Darkwood co-op — Horde host-authoritative sync (Path B)";
    }
}
