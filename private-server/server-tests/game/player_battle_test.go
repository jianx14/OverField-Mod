package game

import (
	"testing"

	"github.com/gookit/slog"
	"gucooing/lolo/config"
	"gucooing/lolo/game/model"
	"gucooing/lolo/gdconf"
	"gucooing/lolo/pkg/alg"
	"gucooing/lolo/pkg/log"
	"gucooing/lolo/protocol/cmd"
	"gucooing/lolo/protocol/proto"
)

func TestMonsterDeadDungeonNormalNoDropAndNextRequest(t *testing.T) {
	oldConf, oldApp, oldGame := config.CONF, log.App, log.Game
	t.Cleanup(func() { config.CONF = oldConf; log.App = oldApp; log.Game = oldGame })
	config.CONF = &config.Config{Resources: &config.Resources{ResourcePath: "../Resource", DataPath: "../data"}}
	log.App = slog.NewStdLogger()
	log.Game = log.App
	gdconf.LoadGameConfig()

	var monsterID uint32
	for _, cfg := range gdconf.GetAllMonsterCharacterConfigure() {
		if proto.EMonsterTag(cfg.NewTag) == proto.EMonsterTag_EMonsterTag_Normal {
			monsterID = uint32(cfg.ID)
			break
		}
	}
	if monsterID == 0 {
		t.Fatal("no normal monster in real configuration")
	}
	conn := new(captureConn)
	player := &model.Player{UserId: 42, Conn: conn, Online: true, LoginUUID: "monster-test"}
	pack := &model.SceneTempPack{TempAreaPack: make(map[uint32]*model.DropItem)}
	dungeon := &model.SceneDungeon{ScenePlayerInfo: &model.ScenePlayerInfo{Player: player, TempPack: pack}}
	g := &Game{userMap: map[uint32]*model.Player{player.UserId: player}}
	g.getWordInfo().allScenePlayer.Store(player.UserId, &ScenePlayer{Player: player, CurScene: dungeon})
	g.newRouter()

	// Exercise the real MonsterDead dispatch and dungeon branch, without a recover.
	for attempt := uint32(0); attempt < 2; attempt++ {
		packetID, monsterIndex := 81+attempt, 100+attempt
		g.routeHandle(conn, player.UserId, player.LoginUUID, &alg.GameMsg{
			PacketHead: &proto.PacketHead{PacketId: packetID, MsgId: cmd.MonsterDeadReq},
			Body:       &proto.MonsterDeadReq{MonsterId: monsterID, MonsterIndex: monsterIndex},
		})
		if len(conn.bodies) != int(attempt)+1 {
			t.Fatalf("expected one reply per kill, got %d", len(conn.bodies))
		}
		rsp, ok := conn.bodies[attempt].(*proto.MonsterDeadRsp)
		if !ok || rsp.Status != proto.StatusCode_StatusCode_OK || rsp.MonsterIndex != monsterIndex || rsp.DropItem != nil || conn.packets[attempt] != packetID {
			t.Fatalf("unexpected no-drop response: %v", conn.bodies[attempt])
		}
	}
	if len(pack.TempAreaPack) != 0 {
		t.Fatalf("normal dungeon monster created drops: %v", pack.TempAreaPack)
	}
	g.routeHandle(conn, player.UserId, player.LoginUUID, &alg.GameMsg{
		PacketHead: &proto.PacketHead{PacketId: 83, MsgId: cmd.BattleEncounterInfoReq},
		Body:       &proto.BattleEncounterInfoReq{EncounterIds: []uint32{123}},
	})
	if len(conn.bodies) != 3 {
		t.Fatalf("request after MonsterDead did not reply: %v", conn.bodies)
	}
	encounter, ok := conn.bodies[2].(*proto.BattleEncounterInfoRsp)
	if !ok || encounter.Status != proto.StatusCode_StatusCode_OK || len(encounter.Encounters) != 1 || encounter.Encounters[0].BattleId != 123 || conn.packets[2] != 83 {
		t.Fatalf("unexpected encounter reply: %v", conn.bodies[2])
	}
}
