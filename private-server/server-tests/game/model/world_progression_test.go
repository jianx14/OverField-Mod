package model

import (
	"encoding/json"
	"gucooing/lolo/config"
	"gucooing/lolo/protocol/proto"
	"os"
	"path/filepath"
	"testing"
)

func setupWorldProgressionTest(t *testing.T) {
	t.Helper()
	loadGiftTestConfig()
	old := config.CONF
	config.CONF = &config.Config{Resources: &config.Resources{ResourcePath: "../../Resource", DataPath: "../../data"}}
	t.Cleanup(func() { config.CONF = old })
}

func queryWorldProgression(t *testing.T, p *Player, level uint32) *proto.WorldLevelAchieveListRsp {
	t.Helper()
	result, err := p.WorldLevelProgression(level)
	if err != nil {
		t.Fatal(err)
	}
	return result
}

func TestWorldProgressionLocalStateAndReadOnly(t *testing.T) {
	setupWorldProgressionTest(t)
	p := &Player{Scene: &SceneModel{WorldLevel: 2}, Dungeon: &DungeonModel{DungeonMap: map[uint32]*DungeonInfo{
		950001: {DungeonID: 950001, AllTaskFinished: true},
		950002: {DungeonID: 950002, LastEnterTime: 10, LastFinishTime: 30},
	}}}
	before, _ := json.Marshal(p)
	result := queryWorldProgression(t, p, 27)
	first := result.Achieves
	if len(first) != 10 {
		t.Fatalf("world conditions=%d, want 10", len(first))
	}
	want := map[uint32]uint64{16000201: 25, 16000202: 1, 16000301: 27, 16000302: 0, 16000401: 27, 16000402: 0, 16000501: 27, 16000502: 0, 16000601: 27, 16000602: 0}
	for i, a := range first {
		if c, ok := want[a.AchieveId]; !ok || a.Count != c {
			t.Fatalf("condition %d count=%d", a.AchieveId, a.Count)
		}
		if i > 0 && first[i-1].AchieveId >= a.AchieveId {
			t.Fatal("unstable ordering")
		}
	}
	levels := result.UnlockWorldLevels
	if len(levels) != 2 || levels[0] != 1 || levels[1] != 2 {
		t.Fatalf("unlocks=%v", levels)
	}
	first[0].Count = 999
	levels[0] = 99
	again := queryWorldProgression(t, p, 27)
	if again.Achieves[0].Count != 25 || again.UnlockWorldLevels[0] != 1 {
		t.Fatal("response alias")
	}
	for _, a := range queryWorldProgression(t, new(Player), 0).Achieves {
		if a.Count != 0 {
			t.Fatal("cross-player progress")
		}
	}
	after, _ := json.Marshal(p)
	if string(before) != string(after) {
		t.Fatal("query mutated save")
	}
}

func TestWorldProgressionNoAutomaticUnlock(t *testing.T) {
	setupWorldProgressionTest(t)
	p := new(Player)
	r := queryWorldProgression(t, p, 100)
	if len(r.UnlockWorldLevels) != 0 || p.Scene != nil || p.Dungeon != nil {
		t.Fatal("query granted progress")
	}
	p.Scene = &SceneModel{WorldLevel: ^uint32(0)}
	if len(queryWorldProgression(t, p, 100).UnlockWorldLevels) != 5 {
		t.Fatal("unconfigured levels leaked")
	}
}

func TestWorldProgressionMissingRulesFailsClosed(t *testing.T) {
	setupWorldProgressionTest(t)
	old := config.CONF.Resources.ResourcePath
	defer func() { config.CONF.Resources.ResourcePath = old }()
	root := t.TempDir()
	config.CONF.Resources.ResourcePath = root
	if _, err := new(Player).WorldLevelProgression(30); err == nil {
		t.Fatal("missing rules accepted")
	}
	if err := os.Mkdir(filepath.Join(root, "Excel"), 0700); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(root, "Excel", "Level.json"), []byte(`{"WorldLevel":{"Datas":[]}}`), 0600); err != nil {
		t.Fatal(err)
	}
	if _, err := new(Player).WorldLevelProgression(30); err == nil {
		t.Fatal("empty rules accepted")
	}
}
