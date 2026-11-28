package game

import (
	"encoding/json"
	"path/filepath"
	"testing"

	"github.com/gookit/slog"
	pb "google.golang.org/protobuf/proto"
	"gucooing/lolo/config"
	"gucooing/lolo/db"
	"gucooing/lolo/game/model"
	"gucooing/lolo/gdconf"
	"gucooing/lolo/pkg/alg"
	"gucooing/lolo/pkg/log"
	"gucooing/lolo/protocol/proto"
)

func loadGardenTestConfig(t *testing.T) {
	t.Helper()
	oldConf, oldApp, oldGame := config.CONF, log.App, log.Game
	t.Cleanup(func() { config.CONF = oldConf; log.App = oldApp; log.Game = oldGame })
	config.CONF = &config.Config{Resources: &config.Resources{ResourcePath: "../Resource", DataPath: "../data"}}
	log.App = slog.NewStdLogger()
	log.Game = log.App
	gdconf.LoadGameConfig()
}

func TestLocalGardenHandlersListsNamesAndInvalidIDs(t *testing.T) {
	loadGardenTestConfig(t)
	c := new(captureConn)
	p := &model.Player{UserId: 42, Conn: c}
	g := new(Game)
	call := func(body pb.Message, fn func(*model.Player, *alg.GameMsg)) interface{} {
		t.Helper()
		c.bodies = nil
		c.packets = nil
		fn(p, &alg.GameMsg{PacketHead: &proto.PacketHead{PacketId: 71}, Body: body})
		if len(c.bodies) != 1 || c.packets[0] != 71 {
			t.Fatalf("must send one correlated reply: %v", c.bodies)
		}
		return c.bodies[0]
	}
	schemes := call(&proto.GardenFurnitureSchemeReq{}, g.GardenFurnitureScheme).(*proto.GardenFurnitureSchemeRsp)
	if schemes.Status != proto.StatusCode_StatusCode_OK || len(schemes.Schemes) != int(gdconf.GetConstant().GardenSchemeNum) {
		t.Fatal("configuration schemes missing")
	}
	empty := call(&proto.GardenSchemeFurnitureListReq{SchemeId: 0}, g.GardenSchemeFurnitureList).(*proto.GardenSchemeFurnitureListRsp)
	if empty.Status != proto.StatusCode_StatusCode_OK || len(empty.FurnitureItemId) != 0 {
		t.Fatal("empty scheme must have no placeholder item")
	}
	p.GetGardenModel().GetGardenSchemeInfo(0).SaveFurniture(map[int64]*model.FurnitureDetailsInfo{5: {FurnitureId: 5, FurnitureItemId: 101}})
	populated := call(&proto.GardenSchemeFurnitureListReq{SchemeId: 0}, g.GardenSchemeFurnitureList).(*proto.GardenSchemeFurnitureListRsp)
	if len(populated.FurnitureItemId) != 1 || populated.FurnitureItemId[0] != 101 {
		t.Fatal("populated list has placeholder")
	}
	renamed := call(&proto.GardenFurnitureSchemeSetNameReq{SchemeId: 0, Name: "Synthetic scheme"}, g.GardenFurnitureSchemeSetName).(*proto.GardenFurnitureSchemeSetNameRsp)
	if renamed.Name != "Synthetic scheme" || p.GetGardenModel().Schemes()[0] != renamed.Name {
		t.Fatal("rename not retained")
	}
	before, _ := json.Marshal(p.Garden)
	bad := gdconf.GetConstant().GardenSchemeNum
	if call(&proto.GardenSchemeFurnitureListReq{SchemeId: bad}, g.GardenSchemeFurnitureList).(*proto.GardenSchemeFurnitureListRsp).Status != proto.StatusCode_StatusCode_BAD_REQ {
		t.Fatal("invalid list accepted")
	}
	if call(&proto.GardenFurnitureSaveReq{SchemeId: bad}, g.GardenFurnitureSave).(*proto.GardenFurnitureSaveRsp).Status != proto.StatusCode_StatusCode_BAD_REQ {
		t.Fatal("invalid save accepted")
	}
	if call(&proto.GardenFurnitureSchemeSetNameReq{SchemeId: bad, Name: "invalid"}, g.GardenFurnitureSchemeSetName).(*proto.GardenFurnitureSchemeSetNameRsp).Status != proto.StatusCode_StatusCode_BAD_REQ {
		t.Fatal("invalid rename accepted")
	}
	after, _ := json.Marshal(p.Garden)
	if string(before) != string(after) {
		t.Fatal("rejected requests changed scheme state")
	}
}

func TestLocalGardenEmptyReplacementPersists(t *testing.T) {
	loadGardenTestConfig(t)
	if err := db.NewDB(&db.Option{Type: db.Sqlite, Dsn: filepath.Join(t.TempDir(), "garden.sqlite"), MaxIdleConns: 1, MaxOpenConns: 1, PersistShardNum: 1, PersistBufSize: 2}); err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() {
		if err := db.Close(); err != nil {
			t.Error(err)
		}
	})
	row, err := db.GetOFHome(42, 9999)
	if err != nil {
		t.Fatal(err)
	}
	garden := &model.SceneGardenData{DBID: row.ID, UserId: 42, SceneId: 9999, GardenFurnitureInfoMap: map[int64]*model.FurnitureDetailsInfo{1: {FurnitureId: 1, FurnitureItemId: 101, Pos: &model.Vector3{}, Rotation: &model.Vector3{}}}}
	garden.Save()
	p := &model.Player{UserId: 42}
	ch := &ChannelInfo{ChannelId: 42, sceneGardenData: garden}
	sp := &ScenePlayer{Player: p, channelInfo: ch}
	ch.SceneGardenFurnitureUpdate(&SceneGardenFurnitureCtx{AllUpdate: true, ScenePlayer: sp})
	if len(garden.GardenFurnitureInfoMap) != 0 {
		t.Fatal("empty replacement did not clear scene")
	}
	saved, err := db.GetOFHome(42, 9999)
	if err != nil {
		t.Fatal(err)
	}
	restored := map[int64]*model.FurnitureDetailsInfo{}
	if err = json.Unmarshal(saved.GardenFurnitureInfoMap, &restored); err != nil {
		t.Fatal(err)
	}
	if len(restored) != 0 {
		t.Fatal("empty replacement was not persisted")
	}
}
