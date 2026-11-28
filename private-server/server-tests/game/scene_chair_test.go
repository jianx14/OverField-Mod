package game

import (
	pb "google.golang.org/protobuf/proto"
	"gucooing/lolo/game/model"
	"gucooing/lolo/pkg/alg"
	"gucooing/lolo/pkg/ofnet"
	"gucooing/lolo/protocol/proto"
	"testing"
)

type chairConn struct {
	ofnet.Conn
	msgs    []pb.Message
	packets []uint32
}

func (c *chairConn) Send(id uint32, m pb.Message) {
	c.msgs = append(c.msgs, pb.Clone(m))
	c.packets = append(c.packets, id)
}
func TestChairRoomCommitAndOccupancy(t *testing.T) {
	g := new(Game)
	c := &ChannelInfo{allPlayer: map[uint32]*ScenePlayer{}, chairSyncChan: make(chan *ChairSyncCtx, 10), doneChan: make(chan struct{})}
	conns := []*chairConn{new(chairConn), new(chairConn)}
	players := make([]*ScenePlayer, 2)
	for i := range players {
		p := &model.Player{UserId: uint32(i + 1), Conn: conns[i]}
		players[i] = &ScenePlayer{Player: p, channelInfo: c}
		c.allPlayer[p.UserId] = players[i]
		g.getWordInfo().allScenePlayer.Store(p.UserId, players[i])
	}
	call := func(i int, chair int64, seat int32, sit bool) *proto.SceneSitChairRsp {
		t.Helper()
		before := len(conns[i].msgs)
		g.SceneSitChair(players[i].Player, &alg.GameMsg{PacketHead: &proto.PacketHead{PacketId: 77}, Body: &proto.SceneSitChairReq{ChairId: chair, SeatId: seat, IsSit: sit}})
		if len(conns[i].msgs) != before {
			t.Fatal("replied before room commit")
		}
		c.SceneChairSync(<-c.chairSyncChan)
		if len(conns[i].msgs) != before+1 || conns[i].packets[before] != 77 {
			t.Fatal("missing/duplicate correlated response")
		}
		return conns[i].msgs[before].(*proto.SceneSitChairRsp)
	}
	if r := call(0, 200, 3, true); r.Status != proto.StatusCode_StatusCode_OK || r.SeatId != 3 {
		t.Fatal(r)
	}
	if conns[1].packets[0] != 0 {
		t.Fatal("observer notification must be unsolicited")
	}
	if call(1, 200, 3, true).Status == proto.StatusCode_StatusCode_OK {
		t.Fatal("occupied seat accepted")
	}
	if c.chaiInfoMap[1].SeatId != 3 || c.chaiInfoMap[2] != nil {
		t.Fatal("rejection mutated state")
	}
	if call(1, 200, 4, true).Status != proto.StatusCode_StatusCode_OK {
		t.Fatal("different bench seat rejected")
	}
	if call(0, 999, 3, false).Status == proto.StatusCode_StatusCode_OK || c.chaiInfoMap[1] == nil {
		t.Fatal("stale leave removed current seat")
	}
	if call(0, 200, 3, false).Status != proto.StatusCode_StatusCode_OK || c.chaiInfoMap[1] != nil {
		t.Fatal("leave failed")
	}
	if call(1, 200, 3, true).Status != proto.StatusCode_StatusCode_OK {
		t.Fatal("released seat unavailable")
	}
	if call(0, 0, 0, true).Status == proto.StatusCode_StatusCode_OK || call(0, 201, -1, true).Status == proto.StatusCode_StatusCode_OK {
		t.Fatal("invalid seat accepted")
	}
	// A queued request from a retired session must not affect its replacement.
	old := players[0]
	replacement := &ScenePlayer{Player: &model.Player{UserId: 1, Conn: conns[0]}, channelInfo: c}
	c.allPlayer[1] = replacement
	c.SceneChairSync(&ChairSyncCtx{Player: old, PlayerId: 1, ChairId: 500, IsSit: true, PacketID: 99, SyncMsg: &proto.SceneSitChairRsp{}})
	if c.chaiInfoMap[1] != nil || conns[0].msgs[len(conns[0].msgs)-1].(*proto.SceneSitChairRsp).Status != proto.StatusCode_StatusCode_PLAYER_NOT_IN_CHANNEL {
		t.Fatal("stale session accepted")
	}
}

func TestChairVehicleAndClosedChannel(t *testing.T) {
	g := new(Game)
	conn := new(chairConn)
	p := &model.Player{UserId: 1, Conn: conn}
	c := &ChannelInfo{allPlayer: map[uint32]*ScenePlayer{}, chairSyncChan: make(chan *ChairSyncCtx, 1), doneChan: make(chan struct{})}
	sp := &ScenePlayer{Player: p, channelInfo: c}
	c.allPlayer[1] = sp
	g.getWordInfo().allScenePlayer.Store(p.UserId, sp)
	g.SceneSitVehicle(p, &alg.GameMsg{PacketHead: &proto.PacketHead{PacketId: 8}, Body: &proto.SceneSitVehicleReq{ChairId: 12, SeatId: 2, IsSit: true}})
	c.SceneChairSync(<-c.chairSyncChan)
	if rsp := conn.msgs[0].(*proto.SceneSitVehicleRsp); rsp.SeatId != 2 || rsp.Status != proto.StatusCode_StatusCode_OK {
		t.Fatal(rsp)
	}
	close(c.doneChan)
	c.chairSyncChan = nil
	g.SceneSitChair(p, &alg.GameMsg{PacketHead: &proto.PacketHead{PacketId: 9}, Body: &proto.SceneSitChairReq{ChairId: 13, IsSit: true}})
	if len(conn.msgs) != 2 || conn.packets[1] != 9 || conn.msgs[1].(*proto.SceneSitChairRsp).Status != proto.StatusCode_StatusCode_PLAYER_NOT_IN_CHANNEL {
		t.Fatal("closed room did not reject")
	}
}
