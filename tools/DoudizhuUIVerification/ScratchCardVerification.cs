using ArcadeModule;
using Newtonsoft.Json.Linq;
using UnityEngine;

internal static class ScratchCardVerification
{
    internal static void Run()
    {
        string path = Path.Combine(Path.GetTempPath(), "arcade-scratch-" + Guid.NewGuid().ToString("N") + ".json");
        int passed = 0;
        try
        {
            var wallet = new DoudizhuWallet(path);
            int changes = 0;
            var panel = new ScratchCardPanel(wallet, () => changes++);
            panel.Open();
            Frame();
            var buy = GUI.Calls.Single(call => call.Kind == "button" && call.Text.StartsWith("购票"));
            GUI.BeginFrame(Center(buy.Rect));
            panel.Draw();
            Check(wallet.ScratchStatus() is { Balance: 9900, TicketId: not null } && changes == 1, "purchase debits shared wallet");

            var saved = JObject.Parse(File.ReadAllText(path));
            var ticket = saved["transactions"]![0]!;
            int prize = new DoudizhuWallet.ScratchTicket(ticket["id"]!.Value<string>()!, ticket["roll"]!.Value<int>()).Prize;
            Drag(EventType.MouseDrag, 170, 265);
            Frame();
            Check(GUI.Calls.Any(call => call.Text.Contains("0%") && call.Text.StartsWith("开奖进度")), "no scratching without a press inside foil");
            Drag(EventType.MouseDown, 160, 261);
            Drag(EventType.MouseDrag, 630, 261);
            Frame();
            Check(GUI.Calls.Any(call => call.Text.StartsWith("开奖进度") && !call.Text.EndsWith("  0%")) && changes == 1, "first stroke removes coating without paying yet");
            Drag(EventType.MouseDrag, 630, 328);
            Drag(EventType.MouseDrag, 160, 328);
            Drag(EventType.MouseDrag, 160, 399);
            Drag(EventType.MouseDrag, 630, 399);
            Drag(EventType.MouseUp, 630, 399);
            Frame();
            Check(wallet.ScratchStatus().TicketId == null && changes == 2, "dragging across the ticket redeems exactly once");
            Check(wallet.ScratchStatus().Balance == 9900 + prize && GUI.Calls.Any(call => call.Text == (prize > 0 ? $"+ {prize:N0} 金币" : "这张未中奖")), "result and balance match the persistent payout");
            GUI.BeginFrame();
            Event.current = new Event { type = EventType.KeyDown, rawType = EventType.KeyDown, keyCode = KeyCode.Escape };
            panel.Draw();
            Check(!panel.Visible, "Escape closes the modal");
            Console.WriteLine($"Scratch card UI verification: {passed}/{passed} passed with recorded IMGUI events and a temporary wallet");

            void Frame()
            {
                GUI.BeginFrame();
                panel.Draw();
            }

            void Drag(EventType type, float x, float y)
            {
                GUI.BeginFrame();
                Event.current = new Event { type = type, rawType = type, mousePosition = new Vector2(x, y) };
                panel.Draw();
            }

            void Check(bool condition, string name)
            {
                if (!condition) throw new InvalidOperationException("Scratch card: " + name);
                passed++;
                Console.WriteLine("PASS scratch card: " + name);
            }
        }
        finally { File.Delete(path); }
    }

    private static Vector2 Center(Rect rect) => new(rect.x + rect.width / 2, rect.y + rect.height / 2);
}
