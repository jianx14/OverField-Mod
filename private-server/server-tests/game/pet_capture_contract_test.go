package game

import (
	"gucooing/lolo/game/model"
	"gucooing/lolo/pkg/alg"
	"gucooing/lolo/protocol/proto"
	"testing"
)

func TestPetListStableCompleteNativeAttributes(t *testing.T) {
	conn := new(captureConn)
	player := &model.Player{Conn: conn}
	player.GetItemModel().ItemPetInfoMap = map[uint32]*model.ItemPetInfo{
		9: {ItemBaseInfo: &model.ItemBaseInfo{ItemId: 200001001}, InstanceId: 9, Integrity: []*model.PetIntegrityData{{Attr: proto.PetAttribute(0), Value: 8}}},
		2: {ItemBaseInfo: &model.ItemBaseInfo{ItemId: 200001002}, InstanceId: 2},
		4: nil, 5: {InstanceId: 5},
	}
	g := new(Game)
	for n := 0; n < 5; n++ {
		g.GetPetReq(player, &alg.GameMsg{PacketHead: &proto.PacketHead{PacketId: 81}, Body: &proto.GetPetReq{EndIndex: 200}})
		got := conn.bodies[len(conn.bodies)-1].(*proto.GetPetRsp)
		if got.Status != proto.StatusCode_StatusCode_OK || got.TotalNum != 2 || got.EndIndex != 2 || len(got.Pets) != 2 || got.Pets[0].InstanceId != 2 || got.Pets[1].InstanceId != 9 || got.Pets[1].Integrity[0].Value != 8 || conn.packets[len(conn.packets)-1] != 81 {
			t.Fatalf("invalid list: %v", got)
		}
	}
	empty := &model.Player{Conn: conn}
	g.GetPetReq(empty, &alg.GameMsg{PacketHead: &proto.PacketHead{PacketId: 82}, Body: &proto.GetPetReq{EndIndex: 200}})
	got := conn.bodies[len(conn.bodies)-1].(*proto.GetPetRsp)
	if got.TotalNum != 0 || len(got.Pets) != 0 {
		t.Fatal("empty inventory result")
	}
}
