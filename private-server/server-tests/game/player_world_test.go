package game

import (
	"github.com/gookit/slog"
	"gucooing/lolo/config"
	"gucooing/lolo/db"
	"gucooing/lolo/game/model"
	"gucooing/lolo/gdconf"
	"gucooing/lolo/pkg/alg"
	"gucooing/lolo/pkg/log"
	"gucooing/lolo/protocol/cmd"
	"gucooing/lolo/protocol/proto"
	"path/filepath"
	"testing"
)

func TestWorldProgressionRouteUsesLocalBasic(t *testing.T) {
	oldConf, oldApp, oldGame := config.CONF, log.App, log.Game
	defer func() { config.CONF = oldConf; log.App = oldApp; log.Game = oldGame }()
	config.CONF = &config.Config{Resources: &config.Resources{ResourcePath: "../Resource", DataPath: "../data"}}
	log.App = slog.NewStdLogger()
	log.Game = log.App
	gdconf.LoadGameConfig()
	if err := db.NewDB(&db.Option{Type: db.Sqlite, Dsn: filepath.Join(t.TempDir(), "world.sqlite"), MaxIdleConns: 1, MaxOpenConns: 1, PersistShardNum: 1, PersistBufSize: 2}); err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() {
		if err := db.Close(); err != nil {
			t.Error(err)
		}
	})
	const uid = 830021
	if _, err := db.GetGameBasicOrCreate(uid); err != nil {
		t.Fatal(err)
	}
	if err := db.UpGameBasic(uid, func(b *db.OFGameBasic) bool { b.Level = 28; return true }); err != nil {
		t.Fatal(err)
	}
	c := new(captureConn)
	p := &model.Player{UserId: uid, Conn: c, Online: true, LoginUUID: "world-test", Scene: &model.SceneModel{WorldLevel: 1}}
	g := &Game{userMap: map[uint32]*model.Player{uid: p}}
	g.newRouter()
	for i := 0; i < 2; i++ {
		g.routeHandle(c, uid, "world-test", &alg.GameMsg{PacketHead: &proto.PacketHead{PacketId: uint32(71 + i), MsgId: cmd.WorldLevelAchieveListReq}, Body: &proto.WorldLevelAchieveListReq{}})
		if len(c.bodies) != i+1 || c.packets[i] != uint32(71+i) {
			t.Fatal("reply count/packet mismatch")
		}
		r := c.bodies[i].(*proto.WorldLevelAchieveListRsp)
		if r.Status != proto.StatusCode_StatusCode_OK || len(r.Achieves) != 10 || r.Achieves[0].Count != 25 || r.Achieves[2].Count != 28 || len(r.UnlockWorldLevels) != 1 {
			t.Fatalf("local projection mismatch: %v", r)
		}
	}
	missing := &model.Player{UserId: uid + 1, Conn: c}
	g.WorldLevelAchieveList(missing, &alg.GameMsg{PacketHead: &proto.PacketHead{PacketId: 73}})
	if c.bodies[2].(*proto.WorldLevelAchieveListRsp).Status != proto.StatusCode_StatusCode_BAD_REQ {
		t.Fatal("missing local player accepted")
	}
}
