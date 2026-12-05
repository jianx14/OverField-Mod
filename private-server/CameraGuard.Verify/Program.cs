using Mono.Cecil;
using OverField.PrivateServer;
using Il2CppInterop.Runtime.InteropTypes;

var count = 0;
void Check(bool ok, string name) { if (!ok) throw new Exception(name); count++; }
long clock = 0;
var logs = new List<string>();
var state = new CameraTraceState(() => clock, logs.Add) { Enabled = true };
state.Begin(1); state.Phase(1, "capture"); state.Step(1, 10, 0); state.After(1, 10, 1, true);
clock = 29999; state.Tick(); Check(!logs.Any(s => s.StartsWith("deadline")), "deadline lower bound");
clock = 30000; state.Tick(); state.Tick(); Check(logs.Count(s => s.StartsWith("deadline")) == 1, "single deadline warning");
state.Step(1, 10, 7); state.After(1, 10, -1, false); clock = 100000; state.Tick();
Check(logs.Contains("iterator-ended") && logs.Count(s => s.StartsWith("deadline")) == 1, "success ends observation");
logs.Clear(); state.Begin(1); state.Step(1, 11, 4); state.Failure(1, "IOException"); clock += 40000; state.Tick();
Check(logs.Contains("exception-type=IOException") && logs.Contains("failed") && !logs.Any(s => s.StartsWith("deadline")), "failure retained without timeout spam");
logs.Clear(); state.Begin(1); state.Step(2, 12, 3); state.After(2, 12, 0, false);
Check(logs.SequenceEqual(new[]{"ready"}), "foreign owner ignored");
state.Step(1, 11, 4); state.Step(1, 12, 7); state.After(1, 12, -1, false);
Check(!logs.Contains("iterator-ended") && !logs.Contains("before-state=7"), "foreign iterator ignored");
state.End(1, "closed"); clock += 40000; state.Tick(); Check(!logs.Any(s => s.StartsWith("deadline")), "closed object never polled");
logs.Clear(); state.Begin(1); state.Begin(2); state.End(1, "closed"); clock += 30000; state.Tick();
Check(logs.Contains("superseded") && logs.Count(s => s.StartsWith("deadline")) == 1, "reentry isolates replacement");
logs.Clear(); state.Begin(2); state.Failure(1, "ForeignException"); Check(!logs.Any(s => s.Contains("ForeignException")), "foreign failure ignored");
for (int i = 0; i < 1000; i++) state.Phase(2, "state=" + i);
Check(logs.Count < 30, "phase log bounded"); clock += 30000; state.Tick(); Check(logs.Any(s => s == "deadline phase=state=999"), "bounded logs preserve last deadline phase");
state.Stop(); logs.Clear(); state.Begin(3); state.Tick(); Check(logs.Count == 0, "stop disables hooks");
var noisy = new CameraTraceState(() => clock, _ => throw new Exception()) { Enabled = true }; noisy.Begin(1); noisy.Tick(); noisy.Failure(1, "Exception"); Check(true, "logging failure cannot escape");
var dummy = typeof(SignatureProbe);
Check(OFSFCameraGuard.Matches(dummy.GetMethod("Good"), dummy, "System.Boolean"), "exact signature accepted");
Check(!OFSFCameraGuard.Matches(dummy.GetMethod("Static"), dummy, "System.Boolean"), "static rejected");
Check(!OFSFCameraGuard.Matches(dummy.GetMethod("Args"), dummy, "System.Boolean"), "arguments rejected");
Check(!OFSFCameraGuard.Matches(dummy.GetMethod("Good"), dummy, "System.Void"), "return mismatch rejected");
Check(!OFSFCameraGuard.Matches(null, dummy, "System.Boolean"), "missing method rejected");
// Read real wrapper metadata with Cecil only: no game assembly loading, native calls or singleton getters.
var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../"));
var wrapper = AssemblyDefinition.ReadAssembly(Path.Combine(root, "libs/Assembly-CSharp.dll"));
var camera = wrapper.MainModule.Types.Single(t => t.FullName == "Il2Cpp.UI_Camera_ViewCtrl");
var iterator = camera.NestedTypes.Single(t => t.Name == "_DelaySave_d__44");
void Method(TypeDefinition t, string name, string result)
{
    var m = t.Methods.Single(m => m.Name == name && m.Parameters.Count == 0);
    Check(!m.IsStatic && !m.IsAbstract && m.ReturnType.FullName == result, "real method " + name);
    Check(t.Fields.Any(f => f.IsStatic && f.FieldType.FullName == "System.IntPtr" && f.Name.StartsWith("NativeMethodInfoPtr_" + name + "_")), "real native metadata " + name);
}
foreach (var name in new[]{"OnReadyCapture", "OnCapture", "OnDisable", "OnDestroy"}) Method(camera, name, "System.Void");
Method(camera, "DelaySave", "Il2CppSystem.Collections.IEnumerator"); Method(iterator, "MoveNext", "System.Boolean");
foreach (var p in new[]{(camera,"_IsCapturing","System.Boolean"),(iterator,"__1__state","System.Int32"),(iterator,"__4__this",camera.FullName)})
{
    var property = p.Item1.Properties.Single(v => v.Name == p.Item2);
    Check(property.PropertyType.FullName == p.Item3 && property.GetMethod != null && !property.GetMethod.IsStatic, "real property " + p.Item2);
}
foreach (var p in new[]{(camera,"_IsCapturing"),(iterator,"__1__state"),(iterator,"__4__this")})
{
    var getter = p.Item1.Properties.Single(v => v.Name == p.Item2).GetMethod;
    Check(getter.Body.Instructions.Any(i => i.Operand is FieldReference f && f.Name.StartsWith("NativeFieldInfoPtr_")), "field getter uses field metadata " + p.Item2);
    Check(!getter.Body.Instructions.Any(i => i.Operand is FieldReference f && f.Name.StartsWith("NativeMethodInfoPtr_")), "field getter has no native method entry " + p.Item2);
}
var firstpass = AssemblyDefinition.ReadAssembly(Path.Combine(root, "libs/Assembly-CSharp-firstpass.dll"));
var es3 = firstpass.MainModule.Types.SingleOrDefault(t => t.Name == "ES3") ?? throw new Exception("ES3 missing");
Console.WriteLine("Real save type: " + es3.FullName);
Check(es3.Methods.Any(m => m.Name == "SaveImage" && m.IsStatic && m.ReturnType.FullName == "System.Void" && m.Parameters.Select(p=>p.ParameterType.FullName).SequenceEqual(new[]{"UnityEngine.Texture2D","System.String"})), "real ES3 exact save target");
var pictures = Path.Combine(root, "scratch", "CameraSaveVerify", "camera-save-tests-" + Guid.NewGuid().ToString("N"), "Pictures", "Over Field");
var alternate = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(pictures)!)!, "Local", "OFSF", "Photos");
var original = Path.Combine(pictures, "Over Field 2026-12-05 23-38-55.png");
var origin = Path.Combine(pictures, "Over Field 2026-12-05 23-38-55 Origin.png");
bool fallback = false; var calls = new List<string>();
Check(CameraSavePolicy.Select(original,pictures,alternate,calls.Add,ref fallback) == original && !fallback, "writable picture preserved");
fallback = false; calls.Clear();
void DenyPictures(string path) { calls.Add(path); if(Path.GetDirectoryName(path) == pictures) throw new UnauthorizedAccessException("private path"); }
Check(CameraSavePolicy.Select(original,pictures,alternate,DenyPictures,ref fallback) == Path.Combine(alternate,Path.GetFileName(original)) && fallback, "access denied falls back");
calls.Clear();
Check(CameraSavePolicy.Select(origin,pictures,alternate,DenyPictures,ref fallback) == Path.Combine(alternate,Path.GetFileName(origin)) && calls.Count == 1, "Origin uses same fallback");
foreach(var path in new[]{Path.Combine(pictures,"save.es3"),Path.Combine(pictures,"Over Field bad.png"),Path.Combine(pictures,"child","Over Field 2026-12-05 23-38-55.png"),Path.Combine(pictures,"..","Over Field 2026-12-05 23-38-55.png")})
{ Check(!CameraSavePolicy.IsCameraPath(path,pictures), "unrelated paths excluded"); }
fallback=false; bool failed=false;
try { CameraSavePolicy.Select(original,pictures,alternate,_=>throw new UnauthorizedAccessException(),ref fallback); } catch(UnauthorizedAccessException) { failed=true; }
Check(failed,"both denied propagates failure");
fallback=false; failed=false;
try { CameraSavePolicy.Select(original,pictures,alternate,_=>throw new InvalidOperationException(),ref fallback); } catch(InvalidOperationException) { failed=true; }
Check(failed && !fallback,"non storage errors not masked");
// Actual I/O only in this process-created temp tree. No Pictures, game or account files touched.
OFSFCameraSave.Probe(original);
Check(!File.Exists(original) && !File.Exists(original+".tmp"),"probe creates no photo or leftover temp");
File.WriteAllText(original+".tmp","sentinel");
failed=false; try { OFSFCameraSave.Probe(original); } catch(IOException) { failed=true; }
Check(failed && File.ReadAllText(original+".tmp") == "sentinel","existing native temporary preserved");
string existingPhoto = Path.Combine(pictures,"Over Field 2026-12-05 23-39-00.png");
File.WriteAllText(existingPhoto,"existing-photo");
OFSFCameraSave.Probe(existingPhoto);
Check(File.ReadAllText(existingPhoto) == "existing-photo" && !File.Exists(existingPhoto+".tmp"),"existing screenshot preserved after actual probe");
fallback=false;
var actualFallback=CameraSavePolicy.Select(original,pictures,alternate,OFSFCameraSave.Probe,ref fallback);
File.WriteAllText(actualFallback,"encoded-placeholder");
Check(fallback && File.Exists(actualFallback) && File.ReadAllText(original+".tmp")=="sentinel","actual occupied tmp selects writable fallback without overwriting");
// Three destination policy: fake probes inspect order without accessing real known folders.
var gamePhotos = Path.Combine(root,"scratch","CameraSaveVerify","GameUserData","OFSF","Photos");
var choices = new[] { gamePhotos, alternate };
int choice = 0; calls.Clear(); var diagnostics = new List<int>();
void DenyPicturesOnly(string path) { calls.Add(path); if (Path.GetDirectoryName(path) == pictures) throw new UnauthorizedAccessException("sensitive-original-path"); }
var gameSelected = CameraSavePolicy.Select(original,pictures,choices,DenyPicturesOnly,ref choice,(i,ex)=>diagnostics.Add(i));
Check(gameSelected == Path.Combine(gamePhotos,Path.GetFileName(original)) && choice == 1 && calls.SequenceEqual(new[]{original,gameSelected}) && diagnostics.SequenceEqual(new[]{0}),"Pictures denied uses GameUserData without probing LocalAppData");
calls.Clear();
var originSelected = CameraSavePolicy.Select(origin,pictures,choices,DenyPicturesOnly,ref choice);
Check(originSelected == Path.Combine(gamePhotos,Path.GetFileName(origin)) && calls.SequenceEqual(new[]{originSelected}) && choice == 1,"sticky Origin retains game destination without reprobing Pictures");
choice = 0; calls.Clear();
Check(CameraSavePolicy.Select(original,pictures,choices,calls.Add,ref choice) == original && choice == 0 && calls.SequenceEqual(new[]{original}),"next capture reset choice zero retries original");
choice = 0; calls.Clear(); diagnostics.Clear();
void DenyFirstTwo(string path) { calls.Add(path); if (Path.GetDirectoryName(path) != alternate) throw new UnauthorizedAccessException("secret-path-and-account"); }
var localSelected = CameraSavePolicy.Select(original,pictures,choices,DenyFirstTwo,ref choice,(i,ex)=>diagnostics.Add(i));
Check(localSelected == Path.Combine(alternate,Path.GetFileName(original)) && choice == 2 && calls.SequenceEqual(new[]{original,Path.Combine(gamePhotos,Path.GetFileName(original)),localSelected}) && diagnostics.SequenceEqual(new[]{0,1}),"Pictures and game denied tries LocalAppData third");
choice = 0; calls.Clear(); diagnostics.Clear(); failed = false;
try { CameraSavePolicy.Select(original,pictures,choices,path=>{calls.Add(path);throw new UnauthorizedAccessException("private");},ref choice,(i,ex)=>diagnostics.Add(i)); } catch (UnauthorizedAccessException) { failed = true; }
Check(failed && calls.Count == 3 && choice == 2 && diagnostics.SequenceEqual(new[]{0,1,2}),"all three denied attempts once each then preserves failure");
choice = 0; calls.Clear();
Check(CameraSavePolicy.Select(original,pictures,choices,DenyPicturesOnly,ref choice,(i,ex)=>throw new InvalidOperationException("logger failed")) == gameSelected && choice == 1,"diagnostic callback failure cannot interrupt fallback");
choice = 0; calls.Clear();
var unrelated = Path.Combine(pictures,"save.es3");
Check(CameraSavePolicy.Select(unrelated,pictures,choices,calls.Add,ref choice) == unrelated && calls.Count == 0 && choice == 0,"three destination policy never probes unrelated save");
// Exercise production-safe labels with a hostile inner exception message; no real I/O.
var saveType = typeof(OFSFCameraSave);
var reportField = saveType.GetField("_report",System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic)!;
var reportFailure = saveType.GetMethod("ReportFailure",System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic)!;
reportField.SetValue(null,true); MelonLoader.MelonLogger.Messages.Clear();
for (int i=0;i<3;i++) reportFailure.Invoke(null,new object[]{i,new CameraStorageException("temporary-create-write-delete",new UnauthorizedAccessException("C:\\private-account\\password-ticket-secret"))});
reportField.SetValue(null,false);
var safeMessages=string.Join("\n",MelonLoader.MelonLogger.Messages);
Check(MelonLoader.MelonLogger.Messages.Count == 3 && safeMessages.Contains("destination=Pictures") && safeMessages.Contains("destination=Game/UserData/OFSF/Photos") && safeMessages.Contains("destination=LocalAppData/OFSF/Photos") && safeMessages.Contains("stage=temporary-create-write-delete") && safeMessages.Contains("error=UnauthorizedAccessException") && safeMessages.Contains("hresult=80070005"),"production labels retain destination stage and cause code");
Check(!safeMessages.Contains("private-account") && !safeMessages.Contains("password-ticket-secret") && !safeMessages.Contains(root) && !safeMessages.Contains(pictures),"production storage logs exclude raw messages and full user paths");
try { OFSFCameraSave.Probe(original); } catch (CameraStorageException storage) { Check(storage.Stage == "temporary-create-write-delete" && storage.InnerException is IOException && storage.Message == "Camera storage probe failed.","actual occupied temp exposes safe stage and retains inner cause"); }
var outside = original; OFSFCameraSave.Redirect(ref outside); Check(outside == original,"save outside iterator untouched");
Console.WriteLine($"CameraGuard verification passed: {count} checks; real wrappers inspected without native execution.");

public class SignatureProbe : Il2CppObjectBase
{
    public SignatureProbe(IntPtr pointer) : base(pointer) { }
    public bool Good() => true;
    public static bool Static() => true;
    public bool Args(int value) => true;
}

namespace MelonLoader
{
    public static class MelonLogger
    {
        public static readonly List<string> Messages = new();
        public static void Msg(string value) { Messages.Add(value); }
        public static void Warning(string value) { Messages.Add(value); }
    }
}
