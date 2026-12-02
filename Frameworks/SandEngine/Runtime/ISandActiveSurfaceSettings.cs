namespace Com.Scheherazade.Common.Frameworks.SandEngine
{
    /// <summary>Optional disturbed-only scheduling policy; ordinary collapse defaults are unchanged.</summary>
    public interface ISandActiveSurfaceSettings
    {
        bool EnableActiveSurfaceSettling { get; }
    }
}
