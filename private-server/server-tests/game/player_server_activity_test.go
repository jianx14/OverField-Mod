package game

import (
	"testing"

	"gucooing/lolo/game/model"
	"gucooing/lolo/gdconf"
	"gucooing/lolo/protocol/proto"
)

func TestServerActivityVisibilityLifecycle(t *testing.T) {
	g := new(Game)
	conn := new(captureConn)
	p := &model.Player{UserId: 99919, LoginUUID: "synthetic-login", Conn: conn}
	g.ResetServerActivityNotice(p)
	t.Cleanup(func() {
		serverActivityCache.Lock()
		delete(serverActivityCache.players, p.UserId)
		serverActivityCache.Unlock()
	})
	content := &gdconf.ServerContent{Activities: []*gdconf.ServerActivity{{ActivityID: 101, Enabled: true, StartTime: 100, EndTime: 200}}}
	assertNotice := func(open bool, id uint32) {
		t.Helper()
		if len(conn.bodies) != 1 {
			t.Fatalf("got %d notices", len(conn.bodies))
		}
		notice, ok := conn.bodies[0].(*proto.ActivityChangeNotice)
		if !ok || notice.IsOpen != open || len(notice.ActivityId) != 1 || notice.ActivityId[0] != id || notice.Status != proto.StatusCode_StatusCode_OK || conn.packets[0] != 0 {
			t.Fatalf("invalid activity notice: %v", conn.bodies)
		}
		conn.bodies = nil
		conn.packets = nil
	}
	g.serverActivityNoticeAt(p, content, 99)
	assertNotice(false, 101)
	g.serverActivityNoticeAt(p, content, 99)
	if len(conn.bodies) != 0 {
		t.Fatal("unchanged heartbeat spam")
	}
	g.serverActivityNoticeAt(p, content, 100)
	assertNotice(true, 101)
	g.serverActivityNoticeAt(p, content, 199)
	if len(conn.bodies) != 0 {
		t.Fatal("unchanged open heartbeat spam")
	}
	g.serverActivityNoticeAt(p, content, 200)
	assertNotice(false, 101)
	g.serverActivityNoticeAt(p, content, 200)
	if len(conn.bodies) != 0 {
		t.Fatal("unchanged closed heartbeat spam")
	}
	g.serverActivityNoticeAt(p, content, 150)
	assertNotice(true, 101)
	g.ResetServerActivityNotice(p)
	g.serverActivityNoticeAt(p, content, 151)
	assertNotice(true, 101)
	g.serverActivityNoticeAt(p, &gdconf.ServerContent{}, 152)
	assertNotice(false, 101)
	g.serverActivityNoticeAt(p, &gdconf.ServerContent{}, 153)
	if len(conn.bodies) != 0 {
		t.Fatal("empty publication heartbeat spam")
	}
}
