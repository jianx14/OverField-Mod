using System.Globalization;
using System.Reflection;
using MelonLoader;

namespace OverField.PrivateServer;

// Only changes an exact camera SaveImage destination while the native iterator runs.
internal static class OFSFCameraSave
{
    [ThreadStatic] private static int _depth;
    [ThreadStatic] private static int _destination;
    private static long _nextReport;
    private static bool _report;
    internal static readonly string Pictures = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures, Environment.SpecialFolderOption.DoNotVerify), "Over Field");
    internal static readonly string Alternate = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OFSF", "Photos");
    private static string _gamePhotos = "";
    internal static void SetGameRoot(string root) => _gamePhotos = Path.Combine(Path.GetFullPath(root), "UserData", "OFSF", "Photos");
    private static string[] Alternatives => new[] { _gamePhotos, Alternate };
    internal static void Enter() => _depth++;
    internal static void Leave() { if (_depth > 0) _depth--; }
    internal static bool Prepare()
    {
        _destination = 0;
        _report = Environment.TickCount64 >= _nextReport;
        if (_report) _nextReport = Environment.TickCount64 + 2000;
        string file = "Over Field " + DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture) + ".png";
        try
        {
            CameraSavePolicy.Select(Path.Combine(Pictures, file), Pictures, Alternatives, Probe, ref _destination, ReportFailure);
            if (_destination != 0 && _report) Log("save-destination=" + Label(_destination));
            return true;
        }
        catch (Exception ex) when (CameraSavePolicy.IsStorageFailure(ex))
        { if (_report) Log("capture-cancelled all-destination-probes-failed storage=" + Cause(ex).GetType().Name); return false; }
    }
    internal static void Redirect(ref string __1)
    {
        if (_depth == 0 || !CameraSavePolicy.IsCameraPath(__1, Pictures)) return;
        __1 = CameraSavePolicy.Select(__1, Pictures, Alternatives, Probe, ref _destination, ReportFailure);
    }
    internal static MethodInfo RequireSaveMethod(Type es3)
    {
        var method = es3.GetMethods(BindingFlags.Public | BindingFlags.Static).SingleOrDefault(m =>
            m.Name == "SaveImage" && m.ReturnType == typeof(void) && m.GetParameters().Select(p => p.ParameterType.FullName)
                .SequenceEqual(new[] { "UnityEngine.Texture2D", "System.String" }));
        return method ?? throw new MissingMethodException();
    }
    private static string Label(int index) => index == 0 ? "Pictures" : index == 1 ? "Game/UserData/OFSF/Photos" : "LocalAppData/OFSF/Photos";
    private static Exception Cause(Exception ex) => ex is CameraStorageException { InnerException: not null } ? ex.InnerException : ex;
    private static void ReportFailure(int index, Exception ex)
    {
        if (!_report) return;
        var cause = Cause(ex);
        Log("storage destination=" + Label(index) + " stage=" + (ex is CameraStorageException se ? se.Stage : "probe") +
            " error=" + cause.GetType().Name + " hresult=" + cause.HResult.ToString("X8"));
    }
    private static void Log(string value) { try { MelonLogger.Warning("[PrivateServer] Camera " + value); } catch { } }
    internal static void Probe(string path)
    {
        string stage = "directory";
        try
        {
            var directory = Path.GetDirectoryName(path)!;
            if (!Directory.Exists(directory)) Directory.CreateDirectory(directory);
            stage = "temporary-create-write-delete";
            if (File.Exists(path + ".tmp")) throw new IOException("Temporary destination occupied.");
            // CreateNew never truncates an existing temporary file. DeleteOnClose removes only our file.
            using (var stream = new FileStream(path + ".tmp", FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose))
            { stream.WriteByte(0); stream.Flush(true); }
            stage = "existing-photo-write";
            if (File.Exists(path)) { using var existing = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None); }
        }
        catch (Exception ex) when (CameraSavePolicy.IsStorageFailure(ex)) { throw new CameraStorageException(stage, ex); }
    }
}
internal sealed class CameraStorageException : IOException
{
    internal string Stage { get; }
    internal CameraStorageException(string stage, Exception inner) : base("Camera storage probe failed.", inner) => Stage = stage;
}
internal static class CameraSavePolicy
{
    internal static bool IsStorageFailure(Exception e) => e is IOException or UnauthorizedAccessException or System.Security.SecurityException;
    internal static bool IsCameraPath(string path, string pictures)
    {
        try
        {
            if (!string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), Path.GetFullPath(pictures).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)) return false;
            string name = Path.GetFileName(path);
            const string prefix = "Over Field ";
            if (!name.StartsWith(prefix, StringComparison.Ordinal)) return false;
            string suffix = name.EndsWith(" Origin.png", StringComparison.Ordinal) ? " Origin.png" : ".png";
            if (!name.EndsWith(suffix, StringComparison.Ordinal)) return false;
            string timestamp = name.Substring(prefix.Length, name.Length - prefix.Length - suffix.Length);
            return DateTime.TryParseExact(timestamp, "yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }
    // Compatibility seam used by the original single-alternate verification.
    internal static string Select(string original, string pictures, string alternate, Action<string> probe, ref bool fallback)
    {
        int choice = fallback ? 1 : 0;
        try { return Select(original, pictures, new[] { alternate }, probe, ref choice); }
        finally { fallback = choice != 0; }
    }
    internal static string Select(string original, string pictures, IReadOnlyList<string> alternatives, Action<string> probe, ref int choice,
        Action<int, Exception>? diagnostic = null)
    {
        if (!IsCameraPath(original, pictures)) return original;
        for (; choice <= alternatives.Count; choice++)
        {
            string target = choice == 0 ? original : Path.Combine(alternatives[choice - 1], Path.GetFileName(original));
            try { probe(target); return target; }
            catch (Exception ex) when (IsStorageFailure(ex))
            {
                try { diagnostic?.Invoke(choice, ex); } catch { }
                if (choice == alternatives.Count) throw;
            }
        }
        throw new IOException("No camera destination available.");
    }
}
