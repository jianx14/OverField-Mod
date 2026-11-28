using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

// Execute the production update/poll methods with controlled dependency readiness.
var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../.."));
var source = CSharpSyntaxTree.ParseText(File.ReadAllText(Path.Combine(root, "mod/TipMsgCore.cs")));
var core = source.GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>().Single(c => c.Identifier.Text == "TipMsgCore");
var methods = core.Members.OfType<MethodDeclarationSyntax>()
    .Where(m => m.Identifier.Text is "updata" or "PollChatMessages");
var probe = "using System; using System.Collections.Generic; public class CoreProbe : ProbeState { int index; bool isonce; "
    + string.Join("\n", methods.Select(m => m.ToFullString())) + " }";
var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
    .Append(typeof(ProbeState).Assembly.Location).Distinct().Select(p => MetadataReference.CreateFromFile(p));
var compilation = CSharpCompilation.Create("CoreProbe", new[] { CSharpSyntaxTree.ParseText(probe) }, references,
    new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
using var stream = new MemoryStream();
var result = compilation.Emit(stream);
if (!result.Success) throw new Exception(string.Join("\n", result.Diagnostics));
var type = Assembly.Load(stream.ToArray()).GetType("CoreProbe")!;
int passed = 0;
ProbeState New()
{
    UIChatSystem.Instance = null;
    PlayerSystem.Instance = new();
    SceneManager.Name = "Home_Day_001_Modify";
    NetPlayer.Instance = new();
    return (ProbeState)Activator.CreateInstance(type)!;
}
void Tick(ProbeState state) => type.GetMethod("updata")!.Invoke(state, null);
void Check(bool ok, string name)
{
    if (!ok) throw new Exception(name);
    Console.WriteLine("PASS " + name); passed++;
}
void StillUpdates(ProbeState state, string name)
{
    Tick(state);
    Check(state.Updates == 1 && NetPlayer.Instance.Updates == 1 && state._chat.Ticks == 1, name);
}
var state = New(); StillUpdates(state, "missing chat UI does not block tools or networking");
state = New(); UIChatSystem.Instance = new(); StillUpdates(state, "missing chat model does not block tools");
state = New(); UIChatSystem.Instance = new() { ChatModel = new() }; StillUpdates(state, "missing message dictionary does not block tools");
state = New(); UIChatSystem.Instance = new() { ChatModel = new() { ChatMessages = new() } }; StillUpdates(state, "missing current channel does not block tools");
state = New(); PlayerSystem.Instance = null; StillUpdates(state, "cached player continues without PlayerSystem");
state = New(); PlayerSystem.Instance!.PlayerEntities = null; StillUpdates(state, "missing player collection does not block cached player");
state = New(); state.mainplayer = null; Tick(state);
Check(state.Updates == 0 && state._chat.Ticks == 1 && state.Initializations == 1 && state.OnceCalls == 0, "unready player waits safely while network still ticks");
state.mainplayer = new(); Tick(state); Tick(state);
Check(state.Updates == 2 && state.OnceCalls == 1, "player becoming ready starts once then updates each frame");
state = New(); SceneManager.Name = "Loading"; Tick(state);
Check(state.Updates == 0 && state._chat.Ticks == 1, "existing scene restriction preserved");
state = New(); var messages = new List<ChatEntry> { new("player", "hello", 1) };
UIChatSystem.Instance = new() { ChatModel = new() { ChatMessages = new() { [eChatChannelType.Current] = messages } } };
Tick(state); Tick(state);
Check(state.Commands == 1 && state.LastCommand == "hello" && state.LastUpdateMessage == "" && state.Message == "", "new chat message dispatches once and is not replayed on next update");
for (int i = messages.Count; i < 499; i++) messages.Add(new("player", "bulk", 1));
Tick(state); messages.Add(new("player", "after clear", 1)); Tick(state);
Check(messages.Count == 1 && state.Commands == 3 && state.LastCommand == "after clear", "history clear resets cursor and next message is dispatched");
Console.WriteLine($"All {passed} checks passed.");

public class ProbeState
{
    public Dictionary<string, object> players = new();
    public object? mainplayer = new();
    public string? Message, MsgName, LastCommand, LastUpdateMessage;
    public int Updates, Commands, OnceCalls, Initializations;
    public FakeChat _chat = new();
    public void Init() => Initializations++;
    public void once() => OnceCalls++;
    public void updatecommand(string? name, string? message) { Updates++; LastUpdateMessage = message; }
    public void command(string name, string message, int type) { Commands++; LastCommand = message; }
}
public class FakeChat { public int Ticks; public void Tick() => Ticks++; }
public class UIChatSystem { public static UIChatSystem? Instance; public ChatModel? ChatModel; }
public class ChatModel { public Dictionary<eChatChannelType, List<ChatEntry>>? ChatMessages; }
public record ChatEntry(string PlayerNickName, string MessageText, int ChatMessageType)
{
    public string Message => MessageText;
}
public enum eChatChannelType { Current }
public class PlayerSystem { public static PlayerSystem? Instance; public Dictionary<string, object>? PlayerEntities = new(); }
public class NetPlayer { public static NetPlayer Instance = new(); public int Updates; public void updata() => Updates++; }
public static class SceneManager { public static string Name = ""; public static Scene GetActiveScene() => new(); }
public class Scene { public string name => SceneManager.Name; }
public static class stc { public static void Log(string message) { } }
