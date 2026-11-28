package model

import (
	"encoding/json"
	pb "google.golang.org/protobuf/proto"
	"gucooing/lolo/protocol/proto"
	"testing"
)

func TestPetIntegrityPersistenceAndWire(t *testing.T) {
	pet := &ItemPetInfo{ItemBaseInfo: &ItemBaseInfo{ItemId: 200001001}, InstanceId: 12,
		Integrity: []*PetIntegrityData{{Attr: proto.PetAttribute(0), Value: 17}, nil, {Attr: proto.PetAttribute(4), Value: 9}}}
	data, err := json.Marshal(pet)
	if err != nil {
		t.Fatal(err)
	}
	var saved ItemPetInfo
	if err = json.Unmarshal(data, &saved); err != nil {
		t.Fatal(err)
	}
	wire, err := pb.Marshal(saved.GetPbPetInstance())
	if err != nil {
		t.Fatal(err)
	}
	var got proto.PetInstance
	if err = pb.Unmarshal(wire, &got); err != nil {
		t.Fatal(err)
	}
	if len(got.Integrity) != 2 || got.Integrity[0].Attr != 0 || got.Integrity[0].Value != 17 || got.Integrity[1].Attr != 4 || got.Integrity[1].Value != 9 {
		t.Fatalf("attributes lost: %v", got.Integrity)
	}
	got.Integrity[0].Value = 99
	if saved.Integrity[0].Value != 17 {
		t.Fatal("protobuf response aliases saved attribute")
	}
	var legacy ItemPetInfo
	if err = json.Unmarshal([]byte(`{"itemId":200001001,"instanceId":12,"integrity":[{}]}`), &legacy); err != nil {
		t.Fatal(err)
	}
	if legacy.GetPbPetInstance() == nil || len(legacy.GetPbPetInstance().Integrity) != 1 {
		t.Fatal("legacy empty attribute is not readable")
	}
}
