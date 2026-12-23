using ArcadeModule;
using Newtonsoft.Json.Linq;
using UnityEngine;

internal static class Program
{
    static int _checks;
    static readonly List<object> Results = new();
    static readonly List<(string Action, JObject? Payload)> Sent = new();
    static int _leaves;

    static void Main(string[] args)
    {
        try
        {
            VerifySeats(); VerifyHandLayout(); VerifyBidding(); VerifySelection(); VerifyGating(); VerifyMinimize();
            VerifyPlayedLayout(); VerifyPlayHistory(); VerifyWallet(); VerifyGuiIsolation(); VerifyCleanup();
            if (args.Length > 0) ExportDraws(Path.GetFullPath(args[0]));
            Console.WriteLine($"Doudizhu UI verification: {_checks}/{_checks} passed (production Draw with recording Unity stubs; no live Unity claim)");
            ScratchCardVerification.Run();
            SaveResults(true);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex); SaveResults(false, ex.ToString()); Environment.ExitCode = 1;
        }
    }

    static void Check(string name, bool passed)
    {
        Results.Add(new { name, passed });
        if (!passed) throw new InvalidOperationException("FAIL " + name);
        _checks++; Console.WriteLine("PASS " + name);
    }
    static void SaveResults(bool passed, string? error = null)
    {
        string root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../.."));
        // Remain within this fixture's own directory; callers may copy the result.
        File.WriteAllText(Path.Combine(root, "verification-report.json"), JObject.FromObject(new
        { passed, passedChecks = _checks, totalChecks = Results.Count, checks = Results, error,
            scope = "Production DoudizhuTable.Draw, recording Unity stubs; not live game or OS input",
            boundaries = new[] { "No running Unity game", "No OS mouse or native Unity IMGUI event dispatch", "No actual font rasterization or game screenshot", "Native UIReader/UIResLoader/avatar atlas resources are stubbed and require in-game acceptance", "No network/server integration" } }).ToString());
    }
    static JObject State(string phase = "playing", string self = "p1", string turn = "p1", int cards = 20)
    {
        return new JObject
        {
            ["gameType"] = "doudizhu", ["phase"] = phase, ["serverNowMs"] = 100000, ["matchId"] = "fixture-match-1", ["version"] = 1,
            ["players"] = new JArray(Enumerable.Range(0, 3).Select(i => new JObject
            { ["id"] = "p"+i, ["nick"] = "Player"+i, ["headId"] = 100+i, ["cardCount"] = "p"+i == self ? cards : 17 })),
            ["ddz"] = new JObject
            {
                ["hand"] = new JArray(Enumerable.Range(0, cards)), ["bottom"] = phase == "bidding" ? new JArray() : new JArray(48, 49, 50),
                ["landlordId"] = phase == "bidding" ? "" : self, ["turnId"] = turn,
                ["lastPlayerId"] = "", ["lastCards"] = new JArray(), ["bids"] = new JArray(),
                ["canPass"] = false, ["deadlineMs"] = 130000
            }
        };
    }
    static void Draw(DoudizhuTable table, bool busy = false, Vector2? click = null)
    {
        GUI.BeginFrame(click);
        table.Draw(busy, (action, payload) => Sent.Add((action, payload == null ? null : (JObject)payload.DeepClone())), () => _leaves++);
    }
    static Rect RectOf(JToken token) => new((float)token["x"]!, (float)token["y"]!, (float)token["width"]!, (float)token["height"]!);
    static Vector2 Center(Rect r) => new(r.x + r.width * .5f, r.y + r.height * .5f);
    static void ClickAction(DoudizhuTable table, string action, bool busy = false)
        => Draw(table, busy, Center(RectOf(table.Diagnostics(busy)["actions"]![action]!["rect"]!)));
    static void ClickCard(DoudizhuTable table, int index, bool busy = false)
        => Draw(table, busy, Center(RectOf(table.Diagnostics(busy)["hand"]![index]!["hit"]!)));
    static int[] Selected(DoudizhuTable table) => table.Diagnostics(false)["selectedCardIds"]!.Values<int>().ToArray();
    static bool Enabled(DoudizhuTable table, string action, bool busy = false) => (bool)table.Diagnostics(busy)["actions"]![action]!["enabled"]!;
    static GUI.Call PlayerCall(string name) => GUI.Calls.Single(c => c.Kind == "label" && c.Text == name);
    static JObject Seat(DoudizhuTable table, string id) => table.Diagnostics(false)["seats"]!.OfType<JObject>().Single(s => (string?)s["id"] == id);
    static int[] Played(DoudizhuTable table, string id) => Seat(table, id)["playedCards"]!.Values<int>().ToArray();
    static bool Contains(Rect outer, Rect inner) => inner.x >= outer.x-.01f && inner.y >= outer.y-.01f && inner.xMax <= outer.xMax+.01f && inner.yMax <= outer.yMax+.01f;
    static bool Overlaps(Rect a, Rect b) => a.x < b.xMax-.01f && b.x < a.xMax-.01f && a.y < b.yMax-.01f && b.y < a.yMax-.01f;
    static void ApplyPlay(DoudizhuTable table, JObject state, string self, string player, string turn, int[] cards)
    {
        state["version"] = (int)state["version"]! + 1;
        state["ddz"]!["lastPlayerId"] = player; state["ddz"]!["turnId"] = turn;
        state["ddz"]!["lastCards"] = new JArray(cards);
        table.Apply(state, self);
    }

    static void VerifySeats()
    {
        for (int self = 0; self < 3; self++)
        {
            using var table = new DoudizhuTable();
            table.Apply(State(self: "p"+self, turn: "p"+self), "p"+self); Draw(table);
            Check($"seat {self}: self is bottom", PlayerCall("Player"+self).Rect.y > 500);
            Check($"seat {self}: next player is right", PlayerCall("Player"+((self+1)%3)).Rect.x > 1000);
            Check($"seat {self}: previous player is left", PlayerCall("Player"+((self+2)%3)).Rect.x < 220);
            Check($"seat {self}: diagnostic identity, head IDs and landlord follow snapshot", table.Diagnostics(false)["seats"]!.OfType<JObject>().All(s =>
                (int)s["headId"]! == 100+int.Parse(((string)s["id"]!)[1..]) && (bool)s["landlord"]! == ((string?)s["id"] == "p"+self)));
            Check($"seat {self}: native avatar resources explicitly stubbed", table.Diagnostics(false)["seats"]!.All(s => !(bool)s["avatarLoaded"]!) && GUI.Calls.Count(c => c.Kind == "label" && c.Text == "玩家") == 3);
        }
    }
    static void VerifyHandLayout()
    {
        foreach (var resolution in new[] { (640,360), (1280,720), (1920,1080), (1024,768), (2560,1080) })
        foreach (int count in new[] { 17, 20 })
        {
            using var table = new DoudizhuTable();
            Screen.width = resolution.Item1; Screen.height = resolution.Item2;
            table.Apply(State(cards: count), "p1"); Draw(table);
            var layout = table.Diagnostics(false);
            var cards = layout["hand"]!.OfType<JObject>().ToArray();
            Check($"{resolution}/{count}: all exposed hit strips are disjoint", cards.Zip(cards.Skip(1),
                (a,b) => RectOf(a["hit"]!).xMax <= RectOf(b["hit"]!).x + .01f).All(x=>x));
            Check($"{resolution}/{count}: full hand stays inside canvas", cards.All(c =>
            {
                Rect r = RectOf(c["rect"]!); return r.x >= 22 && r.xMax <= 1258 && r.y >= 18 && r.yMax <= 702;
            }));
            float expectedScale = MathF.Min(resolution.Item1/1280f, resolution.Item2/720f);
            var matrix = GUI.Calls.First().Matrix;
            Check($"{resolution}/{count}: draw uses uniform centered fit", MathF.Abs(matrix.Scale.x-expectedScale)<.0001f && matrix.Scale.x==matrix.Scale.y &&
                MathF.Abs(matrix.Translation.x-(resolution.Item1-1280*expectedScale)/2)<.01f &&
                MathF.Abs(matrix.Translation.y-(resolution.Item2-720*expectedScale)/2)<.01f);
            Check($"{resolution}/{count}: transformed hand stays in viewport", cards.All(c =>
            {
                var r = matrix.Transform(RectOf(c["rect"]!)); return r.x >= 0 && r.y >= 0 && r.xMax <= resolution.Item1+.1f && r.yMax <= resolution.Item2+.1f;
            }));
            // Real draw's exposed hit strip, not a shortcut that changes selection.
            int expected = (int)cards[1]["cardId"]!;
            ClickCard(table, 1);
            Check($"{resolution}/{count}: exposed second card selects only itself", Selected(table).SequenceEqual(new[] { expected }));
            var selectedRect = RectOf(table.Diagnostics(false)["hand"]![1]!["rect"]!);
            Check($"{resolution}/{count}: selection lifts while staying below actions", selectedRect.y < RectOf(cards[1]["rect"]!).y && selectedRect.y >= 490 && selectedRect.yMax <= 702);
        }
        Screen.width = 1280; Screen.height = 720;
    }
    static void VerifyBidding()
    {
        using var table = new DoudizhuTable();
        var state = State("bidding", cards:17); table.Apply(state, "p1"); Draw(table);
        Check("bidding: bottom cards stay face down", GUI.Calls.Count(c => c.Kind=="label" && c.Text=="?" && c.Rect.y<100)==3);
        Sent.Clear(); ClickAction(table, "bid3");
        Check("bidding: production button sends three points", Sent.Count==1 && Sent[0].Action=="bid" && (int?)Sent[0].Payload?["value"]==3);
        state["ddz"]!["bids"] = new JArray(new JObject { ["id"]="p0", ["value"]=2 }); table.Apply(state,"p1"); Draw(table);
        Check("bidding: scores at or below current maximum are disabled", !Enabled(table,"bid1") && !Enabled(table,"bid2") && Enabled(table,"bid3") && Enabled(table,"bid0"));
        Sent.Clear(); ClickAction(table,"bid2"); Check("bidding: disabled score cannot send", Sent.Count==0);
        state["ddz"]!["turnId"]="p2"; table.Apply(state,"p1");
        Sent.Clear(); ClickAction(table,"bid3"); Check("bidding: another player's turn disables bids", Sent.Count==0 && !Enabled(table,"bid3"));
        state["ddz"]!["turnId"]="p1"; table.Apply(state,"p1");
        Sent.Clear(); ClickAction(table,"bid3",busy:true); Check("bidding: busy disables bids", Sent.Count==0 && !Enabled(table,"bid3",true));
    }
    static void VerifySelection()
    {
        using var table = new DoudizhuTable();
        var state = State(); table.Apply(state,"p1");
        int first = (int)table.Diagnostics(false)["hand"]![0]!["cardId"]!;
        ClickCard(table,0); Check("hand: clicking selects exact card", Selected(table).SequenceEqual(new[]{first}));
        ClickCard(table,0); Check("hand: clicking selected card cancels", Selected(table).Length==0);
        ClickCard(table,0); ClickCard(table,1); Check("hand: multiple cards can be selected", Selected(table).Length==2);
        ClickAction(table,"clear"); Check("hand: reselect button clears selection", Selected(table).Length==0);
        ClickCard(table,2); int chosen=Selected(table).Single();
        Sent.Clear(); ClickAction(table,"play");
        Check("play: production button sends exact selected card", Sent.Count==1 && Sent[0].Action=="play" && Sent[0].Payload!["cards"]!.Values<int>().SequenceEqual(new[]{chosen}));
        state["ddz"]!["hand"] = new JArray(((JArray)state["ddz"]!["hand"]!).Values<int>().Where(c=>c!=chosen));
        table.Apply(state,"p1"); Check("snapshot: cards removed by server are deselected", Selected(table).Length==0);
        ClickCard(table,0,true); Check("hand: busy cannot alter selection", Selected(table).Length==0);
    }
    static void VerifyGating()
    {
        using var table = new DoudizhuTable();
        var state=State(); table.Apply(state,"p1");
        Sent.Clear(); ClickAction(table,"play"); Check("play: empty selection cannot send", Sent.Count==0 && !Enabled(table,"play"));
        ClickCard(table,0); state["ddz"]!["turnId"]="p2"; state["ddz"]!["canPass"]=true; table.Apply(state,"p1");
        Sent.Clear(); ClickAction(table,"play"); ClickAction(table,"pass");
        Check("playing: other turn disables play and pass", Sent.Count==0 && !Enabled(table,"play") && !Enabled(table,"pass"));
        Draw(table); Check("playing: actual buttons reflect disabled state", GUI.Calls.Where(c=>c.Kind=="button" && (c.Text=="不出"||c.Text=="出  牌")).All(c=>!c.Enabled));
        state["ddz"]!["turnId"]="p1"; table.Apply(state,"p1"); Sent.Clear(); ClickAction(table,"play",true); ClickAction(table,"pass",true);
        Check("playing: busy prevents both sends", Sent.Count==0 && !Enabled(table,"play",true) && !Enabled(table,"pass",true));
        state["ddz"]!["canPass"]=false; table.Apply(state,"p1"); Sent.Clear(); ClickAction(table,"pass");
        Check("playing: leader cannot pass", Sent.Count==0 && !Enabled(table,"pass"));
        state["ddz"]!["canPass"]=true; table.Apply(state,"p1"); Sent.Clear(); ClickAction(table,"pass");
        Check("playing: permitted pass sends once and clears selection", Sent.Count==1 && Sent[0].Action=="pass" && Selected(table).Length==0);
    }
    static void VerifyMinimize()
    {
        using var table = new DoudizhuTable(); var state=State(); table.Apply(state,"p1"); ClickCard(table,0);
        int[] selected=Selected(table); int leaves=_leaves;
        ClickAction(table,"minimize",busy:true);
        Check("minimize: remains possible while busy without leaving", (bool)table.Diagnostics(false)["minimized"]! && table.Visible && _leaves==leaves);
        Check("minimize: expanded flag is false while still visible", !table.Expanded && !(bool)table.Diagnostics(false)["expanded"]!);
        table.Apply(state,"p1"); Draw(table);
        Check("minimize: later snapshot preserves minimized state", (bool)table.Diagnostics(false)["minimized"]! && GUI.Calls.Count(c=>c.Kind=="button")==1 && GUI.Calls.Any(c=>c.Text=="返回牌桌"));
        ClickAction(table,"reopen"); Check("reopen: retains selected cards", !(bool)table.Diagnostics(false)["minimized"]! && Selected(table).SequenceEqual(selected));
        Check("reopen: expanded diagnostic is true", table.Expanded && (bool)table.Diagnostics(false)["expanded"]!);
        ClickAction(table,"leave",busy:true); Check("exit: available while busy and closes visible table", !table.Visible && _leaves==leaves+1);
    }
    static void VerifyPlayedLayout()
    {
        for (int selfIndex = 0; selfIndex < 3; selfIndex++)
        for (int playerIndex = 0; playerIndex < 3; playerIndex++)
        foreach (int count in new[] { 1, 10, 20 })
        {
            string self = "p"+selfIndex, player = "p"+playerIndex;
            using var table = new DoudizhuTable(); var state = State(self:self);
            table.Apply(state, self);
            int[] ids = Enumerable.Range(24, count).ToArray();
            ApplyPlay(table, state, self, player, "p"+((playerIndex+1)%3), ids); Draw(table);
            var seat = Seat(table, player); Rect area = RectOf(seat["playArea"]!);
            var rects = seat["playedCardRects"]!.Select(RectOf).ToArray();
            string label = $"plays self={self} seat={player} count={count}";
            Check(label+": exact public cards and one rect per card", Played(table,player).OrderBy(x=>x).SequenceEqual(ids) && rects.Length == count);
            Check(label+": all cards inside own area and canvas", Contains(new Rect(22,18,1236,684),area) && rects.All(r=>Contains(area,r)));
            var diag = table.Diagnostics(false);
            var reserved = diag["hand"]!.Select(c=>RectOf(c["rect"]!)).Concat(diag["actions"]!.Children<JProperty>().Select(a=>RectOf(a.Value["rect"]!))).ToArray();
            Check(label+": no card covers hand or any action", rects.All(r=>reserved.All(other=>!Overlaps(r,other))));
            Check(label+": actual Draw includes every diagnostic card rectangle", rects.All(r=>GUI.Calls.Any(c=>c.Kind=="box" && c.Rect==r)));
            int rows = rects.Select(r=>r.y).Distinct().Count();
            Check(label+": row count and readable exposed rank strip", rows == (player==self || count<=10 ? 1:2) && rects.GroupBy(r=>r.y).All(row=>row.Zip(row.Skip(1),(a,b)=>b.x-a.x>=16).All(x=>x)));
        }
        // Stress all seats at once, including a finished final play. This is a
        // geometry fixture, not a claim that three disjoint legal 20-card hands exist.
        foreach (int count in new[] { 1, 10, 20 })
        {
            using var table = new DoudizhuTable(); var state = State(); table.Apply(state,"p1");
            ApplyPlay(table,state,"p1","p0","p1",Enumerable.Range(0,count).ToArray());
            ApplyPlay(table,state,"p1","p1","p2",Enumerable.Range(20,count).ToArray());
            state["phase"]="finished";
            ApplyPlay(table,state,"p1","p2","",Enumerable.Range(0,count).ToArray()); Draw(table);
            var groups = table.Diagnostics(false)["seats"]!.Select(s=>s["playedCardRects"]!.Select(RectOf).ToArray()).ToArray();
            Check($"plays combined {count}: all three observed plays retained", groups.All(g=>g.Length==count));
            Check($"plays combined {count}: seats never overlap each other", !groups[0].Any(a=>groups[1].Concat(groups[2]).Any(b=>Overlaps(a,b))) && !groups[1].Any(a=>groups[2].Any(b=>Overlaps(a,b))));
        }
    }
    static void VerifyPlayHistory()
    {
        using var table = new DoudizhuTable(); var state = State(); table.Apply(state,"p1");
        ApplyPlay(table,state,"p1","p0","p1",new[]{0});
        Check("history: first authoritative play appears only at its seat", Played(table,"p0").SequenceEqual(new[]{0}) && Played(table,"p1").Length==0 && Played(table,"p2").Length==0);
        ApplyPlay(table,state,"p1","p1","p2",new[]{4});
        Check("history: next play retains previous seat's observed cards", Played(table,"p0").SequenceEqual(new[]{0}) && Played(table,"p1").SequenceEqual(new[]{4}));
        table.Apply((JObject)state.DeepClone(),"p1");
        Check("history: repeated identical snapshot does not clear earlier plays", Played(table,"p0").SequenceEqual(new[]{0}) && Played(table,"p1").SequenceEqual(new[]{4}));
        ApplyPlay(table,state,"p1","p2","p0",new[]{8});
        Check("history: returning turn clears only that player's previous play", Played(table,"p0").Length==0 && Played(table,"p1").SequenceEqual(new[]{4}) && Played(table,"p2").SequenceEqual(new[]{8}));
        ApplyPlay(table,state,"p1","","p2",Array.Empty<int>());
        Check("history: empty authoritative lastCards clears whole trick", table.Diagnostics(false)["seats"]!.All(s=>!s["playedCards"]!.Any()));
        ApplyPlay(table,state,"p1","p0","p1",new[]{12});
        ApplyPlay(table,state,"p1","p1","p2",new[]{16});
        state["matchId"]="fixture-match-2";
        ApplyPlay(table,state,"p1","p2","p0",new[]{20});
        Check("history: match switch removes old plays and retains current public play", Played(table,"p0").Length==0 && Played(table,"p1").Length==0 && Played(table,"p2").SequenceEqual(new[]{20}));
        ApplyPlay(table,state,"p1","p0","p1",new[]{24});
        state["version"]=(int)state["version"]!+2;
        ApplyPlay(table,state,"p1","p1","p2",new[]{28});
        Check("history: missing revisions discard unobservable history", Played(table,"p0").Length==0 && Played(table,"p2").Length==0 && Played(table,"p1").SequenceEqual(new[]{28}));
        table.Apply(null,"p1");
        Check("history: missing state hides table and removes seats", !table.Expanded && !table.Diagnostics(false)["seats"]!.Any());
        table.Apply(state,"p1"); table.Clear();
        Check("history: explicit clear removes cached plays", !table.Diagnostics(false)["seats"]!.Any() && !table.Expanded);
    }
    static void VerifyGuiIsolation()
    {
        foreach (bool busy in new[]{false,true})
        {
            using var table = new DoudizhuTable(); table.Apply(State(),"p1");
            GUI.matrix=Matrix4x4.TRS(new(7,9,0),Quaternion.identity,new(2,3,1));
            GUI.color=new(.1f,.2f,.3f); GUI.contentColor=new(.3f,.4f,.5f); GUI.backgroundColor=new(.6f,.7f,.8f); GUI.enabled=false;
            var matrix=GUI.matrix; var color=GUI.color; var content=GUI.contentColor; var background=GUI.backgroundColor;
            Draw(table,busy);
            Check($"GUI busy={busy}: static drawing never inherits disabled state", GUI.Calls.Where(c=>c.Kind!="button").All(c=>c.Enabled));
            Check($"GUI busy={busy}: all drawing resets caller tints", GUI.Calls.All(c=>c.GlobalColor==Color.white && c.ContentColor==Color.white && c.BackgroundColor==Color.white));
            Check($"GUI busy={busy}: all caller globals restored", GUI.matrix==matrix && GUI.color==color && GUI.contentColor==content && GUI.backgroundColor==background && !GUI.enabled);
            if (busy) Check("GUI busy: actual hand and game action buttons disabled", GUI.Calls.Where(c=>c.Kind=="button" && c.Text!="收起" && c.Text!="退出").All(c=>!c.Enabled));
            ClickAction(table,"minimize",busy); Draw(table,busy);
            Check($"GUI minimized busy={busy}: drawing isolated and enabled", GUI.Calls.All(c=>c.Enabled && c.GlobalColor==Color.white && c.ContentColor==Color.white && c.BackgroundColor==Color.white));
            Check($"GUI minimized busy={busy}: all caller globals restored", GUI.matrix==matrix && GUI.color==color && GUI.contentColor==content && GUI.backgroundColor==background && !GUI.enabled);
            GUI.matrix=Matrix4x4.identity; GUI.color=GUI.contentColor=GUI.backgroundColor=Color.white; GUI.enabled=true;
        }
    }
    static void VerifyWallet()
    {
        using var table = new DoudizhuTable(); var state = State();
        var initialWallet=new JObject { ["balance"]=10000,["error"]="",["lastSettlement"]=null };
        table.SetWallet(initialWallet);
        Check("wallet: explicit JSON null settlement works before joining a room", (string?)table.Diagnostics(false)["walletBalanceText"]=="金币  10,000");
        table.Apply(state,"p1"); Draw(table);
        Check("wallet: new wallet draws before any completed match", (string?)table.Diagnostics(false)["walletBalanceText"]=="金币  10,000");
        state["phase"]="finished"; table.Apply(state,"p1"); Draw(table);
        Check("wallet: explicit JSON null settlement shows pending outcome", (string?)table.Diagnostics(false)["settlementText"]=="本局未计入金币");
        state["phase"]="playing";
        state["players"]![0]!["beans"]=500;
        state["players"]![1]!["beans"]=123;
        state["players"]![2]!["beans"]=null;
        state["ddz"]!["bombCount"]=2; state["ddz"]!["multiplier"]=4; state["ddz"]!["settlementCap"]=1000;
        var wallet=new JObject { ["balance"]=11000,["error"]="",["lastSettlement"]=new JObject { ["matchId"]="fixture-match-1",["delta"]=1000,["refill"]=0 } };
        table.SetWallet(wallet); table.Apply(state,"p1"); Draw(table);
        Check("wallet: self balance uses current wallet instead of stale reported beans", (long?)Seat(table,"p1")["beanBalance"]==11000 && GUI.Calls.Count(c=>c.Text=="金币  11,000")==1);
        var balances=new[]{(Id:"p0",Text:"金币  500"),(Id:"p1",Text:"金币  11,000"),(Id:"p2",Text:"金币  --")};
        Check("wallet: all three balances sit below their own avatar and above their name",balances.All(expected=>
        {
            var balance=GUI.Calls.Single(c=>c.Text==expected.Text); var name=PlayerCall("Player"+expected.Id[1..]);
            return balance.Rect.yMax<=name.Rect.y && GUI.Calls.Any(avatar=>avatar.Text=="玩家" && avatar.Rect.yMax<=balance.Rect.y &&
                avatar.Rect.yMax>=balance.Rect.y-4 && avatar.Rect.x>=balance.Rect.x && avatar.Rect.xMax<=balance.Rect.xMax);
        }));
        Check("wallet: peer balances preserve reported values and unavailable placeholder", (long?)Seat(table,"p0")["beanBalance"]==500 && Seat(table,"p2")["beanBalance"]!.Type==JTokenType.Null && (string?)Seat(table,"p2")["beanBalanceText"]=="金币  --");
        Check("wallet: authoritative multiplier appears at bottom left",GUI.Calls.Any(c=>c.Text=="当前倍率 ×4" && c.Rect.x==64 && c.Rect.y==671 && c.Rect.width==280 && c.Rect.height==24));
        Check("wallet: fixed lowest-player cap is displayed",GUI.Calls.Any(c=>c.Text=="单人输赢上限  1,000 金币"));
        Check("wallet: decorative rules and idle instructions are removed",!GUI.Calls.Any(c=>c.Text.Contains("本地休闲场") || c.Text.Contains("炸弹、王炸翻倍") || c.Text.Contains("按最低余额封顶") || c.Text.Contains("点击手牌选择或取消")));
        state["phase"]="finished"; state["ddz"]!["winnerSide"]="landlord"; table.Apply(state,"p1"); Draw(table);
        Check("wallet: finished screen shows actual capped award without duplicate balance",GUI.Calls.Any(c=>c.Text=="本局金币  +1,000") && GUI.Calls.Count(c=>c.Text=="金币  11,000")==1);
        wallet["balance"]=10000; wallet["lastSettlement"]!["delta"]=-300; wallet["lastSettlement"]!["refill"]=10000;
        table.SetWallet(wallet); Draw(table);
        Check("wallet: loss is signed and auto refill separately visible",GUI.Calls.Any(c=>c.Text=="本局金币  -300") && GUI.Calls.Any(c=>c.Text=="已自动补给 10,000 金币，继续玩吧！"));
        wallet["lastSettlement"]!["matchId"]="other"; table.SetWallet(wallet); Draw(table);
        Check("wallet: another game's award never appears",GUI.Calls.Any(c=>c.Text=="本局未计入金币") && !GUI.Calls.Any(c=>c.Text=="本局金币  -300"));
        wallet["error"]="Disk unavailable"; table.SetWallet(wallet); Draw(table);
        Check("wallet: failed storage does not pretend settlement succeeded",GUI.Calls.Any(c=>c.Text=="金币暂未结算，请稍后重试") && GUI.Calls.Any(c=>c.Text=="金币暂不可用"));
        state["phase"]="cancelled"; table.Apply(state,"p1"); Draw(table);
        Check("wallet: cancelled games explicitly charge nothing",GUI.Calls.Any(c=>c.Text=="本局取消，不扣金币"));
    }
    static void VerifyCleanup()
    {
        var table=new DoudizhuTable(); table.Apply(State(),"p1");
        GUI.matrix=Matrix4x4.TRS(new(7,9,0),Quaternion.identity,new(2,3,1)); GUI.color=new(.1f,.2f,.3f); GUI.contentColor=new(.3f,.4f,.5f); GUI.backgroundColor=new(.6f,.7f,.8f); GUI.enabled=false;
        var matrix=GUI.matrix; var color=GUI.color; var content=GUI.contentColor; var background=GUI.backgroundColor;
        Draw(table); Check("draw: restores caller GUI state", GUI.matrix==matrix && GUI.color==color && GUI.contentColor==content && GUI.backgroundColor==background && !GUI.enabled);
        GUI.matrix=Matrix4x4.identity; GUI.color=GUI.contentColor=GUI.backgroundColor=Color.white; GUI.enabled=true;
        ClickCard(table,0); table.Clear(); Check("clear: resets private selection and visibility", !table.Visible && Selected(table).Length==0 && !(bool)table.Diagnostics(false)["minimized"]!);
        table.Apply(State(),"p1"); Draw(table); var before=Texture2D.Created.Where(t=>!t.Destroyed).ToArray(); table.Dispose();
        Check("dispose: destroys owned textures", before.Length>0 && before.All(t=>t.Destroyed));
        Check("dispose: every table releases its avatar-loader owner", DoudizhuAvatars.Created.All(a=>a.Disposed));
        GUI.BeginFrame(); table.Draw(false,(a,p)=>{},()=>{}); Check("dispose: subsequent draw is silent", !table.Visible && GUI.Calls.Count==0);
    }
    static void ExportDraws(string path)
    {
        using var table=new DoudizhuTable(); var state=State();
        state["ddz"]!["hand"]=new JArray(new[]{53,51,48,45,44,41,39,36,33,31,28,25,22,20,17,13,9,7,4,0});
        state["players"]![0]!["nick"]="上家 · 春风"; state["players"]![1]!["nick"]="你 · 摄像姬"; state["players"]![2]!["nick"]="下家 · 小满";
        state["players"]![0]!["beans"]=500; state["players"]![1]!["beans"]=10000; state["players"]![2]!["beans"]=7500;
        table.SetWallet(new JObject{["balance"]=11000,["error"]="",["lastSettlement"]=null});
        state["ddz"]!["canPass"]=true;
        table.Apply(state,"p1");
        ApplyPlay(table,state,"p1","p2","p0",new[]{16,17,18});
        ApplyPlay(table,state,"p1","p0","p1",new[]{24,25,26});
        ClickCard(table,2); Draw(table);
        var textures=GUI.Calls.Select(c=>c.Texture).Where(t=>t!=null).Cast<Texture2D>().Distinct().ToArray();
        var json=new JObject
        {
            ["scope"]="Recorded production Draw instructions with test data, not an in-game screenshot",
            ["avatarResources"]="Native avatars stubbed; real head icons and atlas drawing require in-game acceptance",
            ["layout"]=table.Diagnostics(false),
            ["width"]=1280,["height"]=720,
            ["calls"]=new JArray(GUI.Calls.Select(c=>new JObject
            {
                ["kind"]=c.Kind,["rect"]=new JArray(c.Rect.x,c.Rect.y,c.Rect.width,c.Rect.height),["text"]=c.Text,["enabled"]=c.Enabled,
                ["texture"]=c.Texture==null?-1:Array.IndexOf(textures,c.Texture),["fontSize"]=c.Style?.fontSize??0,
                ["bold"]=c.Style?.fontStyle==FontStyle.Bold,["align"]=c.Style?.alignment.ToString(),
                ["color"]=c.Style==null?null:new JArray(c.Style.normal.textColor.r,c.Style.normal.textColor.g,c.Style.normal.textColor.b,c.Style.normal.textColor.a),
                ["border"]=c.Style==null?null:new JArray(c.Style.border.left,c.Style.border.right,c.Style.border.top,c.Style.border.bottom)
            })),
            ["textures"]=new JArray(textures.Select(t=>new JObject
            {
                ["width"]=t.width,["height"]=t.height,["rgba"]=Convert.ToBase64String(t.Pixels.SelectMany(c=>new[]{c.r,c.g,c.b,c.a}).Select(v=>(byte)Math.Clamp((int)MathF.Round(v*255),0,255)).ToArray())
            }))
        };
        Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path,json.ToString(Newtonsoft.Json.Formatting.None)); Console.WriteLine("DRAW_EXPORT "+path);
    }
}
