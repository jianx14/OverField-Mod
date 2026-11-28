package model

import (
	"testing"

	pb "google.golang.org/protobuf/proto"
	"gucooing/lolo/protocol/proto"
)

func TestPbDropItemNil(t *testing.T) {
	var drop *DropItem
	if got := drop.PbDropItem(); got != nil {
		t.Fatalf("no drop must stay absent: %v", got)
	}
}

func TestPbDropItemPreservesNormalDrop(t *testing.T) {
	drop := &DropItem{Index: 7, Items: []EBagItemTag{
		&ItemBaseInfo{ItemId: 102, Num: 3, ItemType: proto.EBagItemTag_EBagItemTag_Material, PackType: proto.ItemDetail_PackType_TempStorageArea},
		&ItemBaseInfo{ItemId: 103, Num: 5, ItemType: proto.EBagItemTag_EBagItemTag_Material, PackType: proto.ItemDetail_PackType_TempStorageArea},
	}}
	want := &proto.DropItem{Index: 7, Items: []*proto.ItemDetail{
		{MainItem: &proto.ItemInfo{ItemId: 102, ItemTag: proto.EBagItemTag_EBagItemTag_Material, Item: &proto.ItemInfo_BaseItem{BaseItem: &proto.BaseItem{ItemId: 102, Num: 3}}}, PackType: proto.ItemDetail_PackType_TempStorageArea},
		{MainItem: &proto.ItemInfo{ItemId: 103, ItemTag: proto.EBagItemTag_EBagItemTag_Material, Item: &proto.ItemInfo_BaseItem{BaseItem: &proto.BaseItem{ItemId: 103, Num: 5}}}, PackType: proto.ItemDetail_PackType_TempStorageArea},
	}}
	got := drop.PbDropItem()
	if !pb.Equal(got, want) {
		t.Fatalf("drop fields or order changed: got %v want %v", got, want)
	}
	wire, err := pb.Marshal(got)
	if err != nil {
		t.Fatal(err)
	}
	roundTrip := new(proto.DropItem)
	if err := pb.Unmarshal(wire, roundTrip); err != nil {
		t.Fatal(err)
	}
	if !pb.Equal(roundTrip, want) {
		t.Fatalf("drop wire fields changed: %v", roundTrip)
	}
}

func TestPbDropItemEmptyNonNil(t *testing.T) {
	got := (&DropItem{Index: 9}).PbDropItem()
	if got == nil || got.Index != 9 || len(got.Items) != 0 {
		t.Fatalf("empty non-nil drop changed: %v", got)
	}
}
