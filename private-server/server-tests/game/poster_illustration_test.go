package game

import (
	"reflect"
	"testing"

	"github.com/gookit/slog"
	"gucooing/lolo/config"
	"gucooing/lolo/game/model"
	"gucooing/lolo/gdconf"
	"gucooing/lolo/pkg/alg"
	"gucooing/lolo/pkg/log"
	"gucooing/lolo/protocol/excel"
	"gucooing/lolo/protocol/proto"
)

func TestLocalPosterIllustrationList(t *testing.T) {
	oldConf, oldLog := config.CONF, log.App
	t.Cleanup(func() { config.CONF, log.App = oldConf, oldLog })
	config.CONF = &config.Config{Resources: &config.Resources{ResourcePath: "../Resource", DataPath: "../data"}}
	log.App = slog.NewStdLogger()
	gdconf.LoadGameConfig()

	// Distinct poster and illustration IDs catch accidentally returning PosterId.
	configs := gdconf.GetPosterAllMap()
	fixtures := map[uint32]*gdconf.PosterAllInfo{
		910001: {PosterInfo: &excel.PosterConfigure{IllustrationID: 920020}},
		910002: {PosterInfo: &excel.PosterConfigure{IllustrationID: 920010}},
		910003: {PosterInfo: &excel.PosterConfigure{IllustrationID: 920020}},
		910004: {PosterInfo: &excel.PosterConfigure{IllustrationID: 0}},
		910005: {PosterInfo: &excel.PosterConfigure{IllustrationID: -1}},
		910006: {PosterInfo: &excel.PosterConfigure{IllustrationID: 920030}},
		910007: {}, // Missing poster configuration.
		910008: nil,
		910009: {PosterInfo: &excel.PosterConfigure{IllustrationID: 920040}},
		920010: {PosterIllustration: &excel.PosterIllustrationConfigure{ID: 920010, IsShow: false}},
		920020: {PosterIllustration: &excel.PosterIllustrationConfigure{ID: 920020, IsShow: true}},
		920030: {}, // Missing illustration configuration; 920040 is absent entirely.
	}
	for id, fixture := range fixtures {
		old, existed := configs[id]
		t.Cleanup(func() {
			if existed {
				configs[id] = old
			} else {
				delete(configs, id)
			}
		})
		configs[id] = fixture
	}

	for _, tc := range []struct {
		name    string
		posters map[uint32]*model.ItemPosterInfo
		want    []uint32
	}{
		{
			name: "duplicate instances",
			posters: map[uint32]*model.ItemPosterInfo{
				1: {PosterId: 910001, InstanceId: 1},
				2: {PosterId: 910001, InstanceId: 2},
			},
			want: []uint32{920020},
		},
		{
			name: "mapped shared sorted and hidden illustrations",
			posters: map[uint32]*model.ItemPosterInfo{
				1: {PosterId: 910001, InstanceId: 1},
				2: {PosterId: 910002, InstanceId: 2},
				3: {PosterId: 910003, InstanceId: 3},
			},
			want: []uint32{920010, 920020},
		},
		{
			name: "invalid entries alongside valid ownership",
			posters: map[uint32]*model.ItemPosterInfo{
				1: {PosterId: 910001},
				2: nil,
				3: {PosterId: 919999},
				4: {PosterId: 910004},
				5: {PosterId: 910005},
				6: {PosterId: 910006},
				7: {PosterId: 910007},
				8: {PosterId: 910008},
				9: {PosterId: 910009},
			},
			want: []uint32{920020},
		},
		{name: "empty inventory", posters: map[uint32]*model.ItemPosterInfo{}, want: []uint32{}},
		{name: "nil inventory", want: []uint32{}},
	} {
		t.Run(tc.name, func(t *testing.T) {
			c := new(captureConn)
			p := &model.Player{Conn: c, Item: &model.ItemModel{ItemPosterMap: tc.posters}}
			before := make(map[uint32]*model.ItemPosterInfo, len(tc.posters))
			for id, poster := range tc.posters {
				if poster != nil {
					copy := *poster
					before[id] = &copy
				} else {
					before[id] = nil
				}
			}
			for attempt := 0; attempt < 3; attempt++ {
				c.bodies, c.packets = nil, nil
				new(Game).PosterIllustrationList(p, &alg.GameMsg{
					PacketHead: &proto.PacketHead{PacketId: 1423},
					Body:       &proto.PosterIllustrationListReq{},
				})
				if len(c.bodies) != 1 || c.packets[0] != 1423 {
					t.Fatalf("expected one reply with original packet ID, got %v", c.packets)
				}
				rsp, ok := c.bodies[0].(*proto.PosterIllustrationListRsp)
				if !ok || rsp.Status != proto.StatusCode_StatusCode_OK {
					t.Fatalf("unexpected response: %v", c.bodies[0])
				}
				got := make([]uint32, 0, len(rsp.PosterIllustrations))
				for _, illustration := range rsp.PosterIllustrations {
					if illustration == nil || illustration.Status != proto.RewardStatus_Reward {
						t.Fatalf("reward status changed: %v", illustration)
					}
					got = append(got, illustration.PosterIllustrationId)
				}
				if !reflect.DeepEqual(got, tc.want) {
					t.Fatalf("illustration IDs = %v, want %v", got, tc.want)
				}
				if !reflect.DeepEqual(p.Item.ItemPosterMap, before) {
					t.Fatal("listing changed owned poster instances")
				}
			}
		})
	}
}
