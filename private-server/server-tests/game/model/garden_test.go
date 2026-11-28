package model

import (
	"encoding/json"
	"reflect"
	"testing"

	"gucooing/lolo/gdconf"
	"gucooing/lolo/protocol/proto"
)

func TestLocalGardenSchemeSnapshotAndRoundTrip(t *testing.T) {
	loadGiftTestConfig()
	garden := &GardenModel{}
	scheme := garden.GetGardenSchemeInfo(0)
	source := map[int64]*FurnitureDetailsInfo{
		12: {FurnitureId: 12, FurnitureItemId: 101, Pos: &Vector3{X: 10}, Rotation: &Vector3{Y: 20}, LayerNum: 2},
		9:  {FurnitureId: 9, FurnitureItemId: 101},
		99: nil,
	}
	scheme.SaveFurniture(source)
	source[12].Pos.X = 90
	source[12].Rotation.Y = 80
	source[12].LayerNum = 5
	delete(source, 9)
	if got := scheme.FurnitureInfoMap[12]; got.Pos.X != 10 || got.Rotation.Y != 20 || got.LayerNum != 2 {
		t.Fatal("saved snapshot aliases scene furniture")
	}
	if got := scheme.FurnitureItemId(); !reflect.DeepEqual(got, []uint32{101, 101}) {
		t.Fatalf("list must retain multiplicity without leading zeroes: %v", got)
	}
	details := scheme.FurnitureDetailsInfos()
	if len(details) != 2 || details[0].FurnitureId != 9 || details[0].Pos == nil || details[1].FurnitureId != 12 {
		t.Fatalf("invalid sorted placement list: %v", details)
	}
	details[1].Pos.X = 70
	if scheme.FurnitureInfoMap[12].Pos.X != 10 {
		t.Fatal("apply reply aliases snapshot")
	}
	bin, err := json.Marshal(garden)
	if err != nil {
		t.Fatal(err)
	}
	restored := new(GardenModel)
	if err = json.Unmarshal(bin, restored); err != nil {
		t.Fatal(err)
	}
	if !reflect.DeepEqual(restored.GetGardenSchemeInfo(0).FurnitureItemId(), []uint32{101, 101}) {
		t.Fatal("snapshot did not survive persistence codec")
	}
	scheme.SaveFurniture(nil)
	if len(scheme.FurnitureDetailsInfos()) != 0 || len(scheme.FurnitureItemId()) != 0 {
		t.Fatal("empty save must replace previous scheme")
	}
}

func TestLocalGardenSchemeConfigurationAndInvalidIDs(t *testing.T) {
	loadGiftTestConfig()
	garden := new(GardenModel)
	count := gdconf.GetConstant().GardenSchemeNum
	schemes := garden.Schemes()
	if uint32(len(schemes)) != count || count == 0 {
		t.Fatalf("configuration slots: %v", schemes)
	}
	for id := uint32(0); id < count; id++ {
		if _, ok := schemes[id]; !ok {
			t.Fatalf("missing zero-based slot %d", id)
		}
	}
	garden.GetGardenSchemeInfo(0).SchemeName = "Synthetic scheme"
	if garden.Schemes()[0] != "Synthetic scheme" {
		t.Fatal("name lost")
	}
	before, _ := json.Marshal(garden)
	if garden.GetGardenSchemeInfo(count) != nil || garden.GetGardenSchemeInfo(^uint32(0)) != nil {
		t.Fatal("accepted invalid scheme")
	}
	after, _ := json.Marshal(garden)
	if string(before) != string(after) {
		t.Fatal("invalid IDs created persisted slots")
	}
}

func TestLocalGardenBaseInfoAndZeroVectors(t *testing.T) {
	loadGiftTestConfig()
	scene := &SceneGardenData{GardenFurnitureInfoMap: map[int64]*FurnitureDetailsInfo{1: {FurnitureId: 1, FurnitureItemId: 5040001}, 2: {FurnitureId: 2, FurnitureItemId: 5040001}, 3: {FurnitureId: 3, FurnitureItemId: 5040002}, 4: {FurnitureId: 4, FurnitureItemId: 0xffffffff}, 5: nil}, PasswordExpireTime: 12345, IsOpen: true}
	got := scene.GardenBaseInfo()
	if got.FurnitureNum != 926 || scene.SceneGardenData().FurnitureCurrentPointNum != 926 || got.FurnitureLimitNum != gdconf.GetConstant().FurnitureLimitNum || got.PasswordExpireTime != 12345 || !got.IsOpen {
		t.Fatalf("base info not reconstructed: %v", got)
	}
	if v := ToVector3(nil); *v != (Vector3{}) {
		t.Fatal("omitted vector should mean zero")
	}
	info := (&FurnitureDetailsInfo{FurnitureId: 1}).FurnitureDetailsInfo()
	if !reflect.DeepEqual(info.Pos, &proto.Vector3{}) || !reflect.DeepEqual(info.Rotation, &proto.Vector3{}) {
		t.Fatal("omitted coordinates should be usable zero vectors")
	}
}
