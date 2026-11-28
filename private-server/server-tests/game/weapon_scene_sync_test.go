package game

import (
	"testing"

	"github.com/gookit/slog"
	pb "google.golang.org/protobuf/proto"
	"gucooing/lolo/config"
	"gucooing/lolo/game/model"
	"gucooing/lolo/gdconf"
	"gucooing/lolo/pkg/alg"
	"gucooing/lolo/pkg/log"
	"gucooing/lolo/protocol/cmd"
	"gucooing/lolo/protocol/proto"
)

// Decode the actual binary broadcast received by another player, rather than
// inspecting only the queued server-side synchronization context.
type weaponSceneObserverConn struct {
	captureConn
	packets  []uint32
	commands []uint32
	wire     [][]byte
}

func (c *weaponSceneObserverConn) SendBin(packetID, command uint32, body []byte) {
	c.packets = append(c.packets, packetID)
	c.commands = append(c.commands, command)
	c.wire = append(c.wire, append([]byte(nil), body...))
}

func TestLocalWeaponSceneBroadcast(t *testing.T) {
	oldConf, oldApp, oldGame, oldTicks := config.CONF, log.App, log.Game, model.OneSTickCount
	defer func() { config.CONF, log.App, log.Game, model.OneSTickCount = oldConf, oldApp, oldGame, oldTicks }()
	config.CONF = &config.Config{Resources: &config.Resources{ResourcePath: "../Resource", DataPath: "../data"}}
	log.App = slog.NewStdLogger()
	log.Game = log.App
	gdconf.LoadGameConfig()
	model.OneSTickCount = 20

	for _, tc := range []struct {
		name               string
		transfer, heldTool bool
	}{
		{name: "equip unused weapon"},
		{name: "transfer from teammate", transfer: true},
		{name: "held tool uses explicit character", heldTool: true},
	} {
		t.Run(tc.name, func(t *testing.T) {
			const actorID, observerID, char1, char2 = 741001, 741002, 101001, 101002
			ownerConn := new(captureConn)
			observerConn := new(weaponSceneObserverConn)
			p := &model.Player{UserId: actorID, Conn: ownerConn}
			p.GetTeamModel().GetTeamInfo().Char1 = char1
			p.GetTeamModel().GetTeamInfo().Char2 = char2
			for _, id := range []uint32{char1, char2} {
				p.GetCharacterModel().GetCharacterMap()[id] = &model.CharacterInfo{CharacterId: id}
			}
			makeWeapon := func(instance, template, wearer uint32) *model.ItemWeaponInfo {
				w := &model.ItemWeaponInfo{ItemBaseInfo: &model.ItemBaseInfo{ItemId: template, ItemType: proto.EBagItemTag_EBagItemTag_Weapon}, InstanceId: instance, WeaponId: template, Star: 3, WearerId: wearer}
				p.GetItemModel().GetItemWeaponMap()[instance] = w
				return w
			}
			oldWeapon := makeWeapon(11, 110001, char1)
			newWeapon := makeWeapon(12, 110002, 0)
			c1 := p.GetCharacterModel().GetCharacterInfo(char1)
			c1.GetEquipmentPreset(0).WeaponInstanceId = oldWeapon.InstanceId
			if tc.transfer {
				newWeapon.WearerId = char2
				p.GetCharacterModel().GetCharacterInfo(char2).GetEquipmentPreset(0).WeaponInstanceId = newWeapon.InstanceId
			}
			g := &Game{worldTask: model.NewWorldTask()}
			ch := &ChannelInfo{game: g, serverSceneSyncChan: make(chan *ServerSceneSyncCtx, 4), sceneServerDatas: make(map[uint32]*proto.ServerSceneSyncData), weatherType: g.worldTask.Weather()}
			sp := &ScenePlayer{Player: p, channelInfo: ch, CurScene: &model.ScenePlayerInfo{Player: p, Team: p.GetTeamModel().GetTeamInfo()}}
			g.getWordInfo().allScenePlayer.Store(p.UserId, sp)
			// Only the observer is attached as a broadcast recipient; the actor
			// independently receives its normal request response.
			ch.allPlayer = map[uint32]*ScenePlayer{observerID: {Player: &model.Player{UserId: observerID, Conn: observerConn}}}
			if tc.heldTool {
				g.CharacterGatherWeaponUpdate(p, &alg.GameMsg{PacketHead: &proto.PacketHead{PacketId: 82}, Body: &proto.CharacterGatherWeaponUpdateReq{CharacterId: char1, WeaponId: newWeapon.InstanceId}})
			} else {
				g.CharacterEquipUpdate(p, &alg.GameMsg{PacketHead: &proto.PacketHead{PacketId: 82}, Body: &proto.CharacterEquipUpdateReq{CharId: char1, EquipmentPreset: &proto.EquipmentPreset{Weapon: newWeapon.InstanceId}}})
			}
			if len(ownerConn.bodies) != 1 || ownerConn.packets[0] != 82 {
				t.Fatal("actor response missing")
			}
			if !tc.heldTool {
				rsp := ownerConn.bodies[0].(*proto.CharacterEquipUpdateRsp)
				if rsp.Status != proto.StatusCode_StatusCode_OK || c1.GetEquipmentPreset(0).WeaponInstanceId != newWeapon.InstanceId {
					t.Fatal("actor did not equip requested weapon")
				}
				found := false
				for _, character := range rsp.Character {
					if character.CharacterId == char1 {
						for _, preset := range character.EquipmentPresets {
							if preset.PresetIndex == 0 && preset.Weapon == newWeapon.InstanceId {
								found = true
							}
						}
					}
				}
				if !found {
					t.Fatal("actor response lost requested weapon instance")
				}
			} else if ownerConn.bodies[0].(*proto.CharacterGatherWeaponUpdateRsp).Status != proto.StatusCode_StatusCode_OK {
				t.Fatal("held tool request rejected")
			}
			for len(ch.serverSceneSyncChan) > 0 {
				ch.serverSceneSync(<-ch.serverSceneSyncChan)
			}
			ch.channelTick()
			if len(observerConn.wire) != 1 || observerConn.commands[0] != cmd.ServerSceneSyncDataNotice || observerConn.packets[0] != 0 {
				t.Fatalf("observer broadcast missing or wrong envelope: %v", observerConn.commands)
			}
			notice := new(proto.ServerSceneSyncDataNotice)
			if err := pb.Unmarshal(observerConn.wire[0], notice); err != nil {
				t.Fatal(err)
			}
			seen := map[uint32]*proto.SceneCharacter{}
			for _, data := range notice.Data {
				if data.PlayerId != actorID {
					t.Fatalf("wrong actor: %d", data.PlayerId)
				}
				for _, update := range data.ServerData {
					if update.ActionType != proto.SceneActionType_SceneActionType_UPDATE_EQUIP {
						t.Fatal("wrong action")
					}
					for _, c := range []*proto.SceneCharacter{update.Player.GetTeam().GetChar1(), update.Player.GetTeam().GetChar2(), update.Player.GetTeam().GetChar3()} {
						if c != nil {
							seen[c.CharId] = c
						}
					}
				}
			}
			got := seen[char1]
			if got == nil {
				t.Fatalf("observer has no target character: %v", seen)
			}
			if tc.heldTool {
				if got.GatherWeapon != newWeapon.WeaponId || got.WeaponId != oldWeapon.WeaponId {
					t.Fatalf("held tool/weapon mismatch: %v", got)
				}
			} else if got.WeaponId != newWeapon.WeaponId || got.WeaponStar != newWeapon.Star {
				t.Fatalf("observer weapon differs from actor: %v", got)
			}
			if tc.transfer && (seen[char2] == nil || seen[char2].WeaponId != 0) {
				t.Fatalf("previous wearer not cleared: %v", seen)
			}
		})
	}
}
