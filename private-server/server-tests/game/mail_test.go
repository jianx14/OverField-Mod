package game

import (
	"bytes"
	"encoding/json"
	"math"
	"net/http/httptest"
	"path/filepath"
	"strings"
	"testing"
	"time"

	"github.com/gin-gonic/gin"
	pb "google.golang.org/protobuf/proto"
	"gucooing/lolo/db"
	"gucooing/lolo/game/model"
	"gucooing/lolo/pkg/alg"
	"gucooing/lolo/protocol/proto"
)

func mailTestDB(t *testing.T) {
	t.Helper()
	loadGardenTestConfig(t)
	if err := db.NewDB(&db.Option{Type: db.Sqlite, Dsn: filepath.Join(t.TempDir(), "mail.db"), MaxOpenConns: 1, MaxIdleConns: 1, PersistShardNum: 1}); err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { _ = db.Close() })
}
func queueTestMail(t *testing.T, key string, uid uint32, items ...*proto.BaseItem) *db.OFMailDelivery {
	t.Helper()
	m := &proto.MailBriefData{Title: "Synthetic title", Content: "Synthetic content", Sender: "Local server", OverdueDay: 7, Items: items}
	bin, err := pb.MarshalOptions{Deterministic: true}.Marshal(m)
	if err != nil {
		t.Fatal(err)
	}
	row, err := db.EnqueueMail(key, uid, bin)
	if err != nil {
		t.Fatal(err)
	}
	return row
}
func TestMailPersistenceClaimsAndDelete(t *testing.T) {
	mailTestDB(t)
	g := new(Game)
	c := new(captureConn)
	p := &model.Player{UserId: 4444, Conn: c}
	row := queueTestMail(t, "test-single", p.UserId, &proto.BaseItem{ItemId: 10, Num: 7})
	if err := g.SyncMailbox(p, true); err != nil {
		t.Fatal(err)
	}
	if len(c.bodies) != 1 || c.bodies[0].(*proto.ReceiveMailNotice).Mail.MailId != row.ID {
		t.Fatal("missing online notification")
	}
	if err := g.SyncMailbox(p, true); err != nil {
		t.Fatal(err)
	}
	if len(c.bodies) != 1 {
		t.Fatal("duplicate delivery")
	}
	call := func(op proto.MailOperateType) *proto.OperateMailsRsp {
		c.bodies = nil
		c.packets = nil
		g.OperateMails(p, &alg.GameMsg{PacketHead: &proto.PacketHead{PacketId: 991}, Body: &proto.OperateMailsReq{OperateType: op, MailId: row.ID}})
		if len(c.bodies) != 1 || c.packets[0] != 991 {
			t.Fatal("uncorrelated response")
		}
		return c.bodies[0].(*proto.OperateMailsRsp)
	}
	if r := call(proto.MailOperateType_MailOperateType_READ); r.Status != 0 || r.Mails[0].MailState != proto.MailState_MailState_UNCLAIM {
		t.Fatal(r)
	}
	if r := call(proto.MailOperateType_MailOperateType_DELETE_ALL_READED); len(r.DeletedMailIds) != 0 {
		t.Fatal("deleted unclaimed reward")
	}
	if r := call(proto.MailOperateType_MailOperateType_CLAIM); r.Status != 0 || len(r.ClaimResult) != 1 {
		t.Fatal(r)
	}
	if r := call(proto.MailOperateType_MailOperateType_CLAIM); r.Status != 0 || len(r.ClaimResult) != 0 {
		t.Fatal("duplicate grant")
	}
	if p.Item.GetItemBaseInfo(10).Num != 7 {
		t.Fatal("wrong reward balance")
	}
	record, err := db.GetOFGameByUserId(p.UserId)
	if err != nil {
		t.Fatal(err)
	}
	restored := new(model.Player)
	if err := json.Unmarshal(record.BinData, restored); err != nil {
		t.Fatal(err)
	}
	if restored.Item.GetItemBaseInfo(10).Num != 7 || restored.Mail.Mails[row.ID].MailState != proto.MailState_MailState_CLAIMED {
		t.Fatal("claim and inventory not durably paired")
	}
	if r := call(proto.MailOperateType_MailOperateType_COLLECT); !r.CollectStatus {
		t.Fatal("collect failed")
	}
	if r := call(proto.MailOperateType_MailOperateType_DELETE_ALL_READED); len(r.DeletedMailIds) != 0 {
		t.Fatal("deleted collected mail")
	}
	call(proto.MailOperateType_MailOperateType_COLLECT)
	if r := call(proto.MailOperateType_MailOperateType_DELETE_ALL_READED); len(r.DeletedMailIds) != 1 {
		t.Fatal("delete failed")
	}
	if err := g.SyncMailbox(p, false); err != nil {
		t.Fatal(err)
	}
	if len(p.Mail.Mails) != 0 {
		t.Fatal("deleted mail resurrected")
	}
}
func TestMailAdminAuthQueueIdempotency(t *testing.T) {
	mailTestDB(t)
	_, err := db.GetOFGameByUserId(5555)
	if err != nil {
		t.Fatal(err)
	}
	token := strings.Repeat("s", 40)
	router := gin.New()
	g := new(Game)
	g.RegisterMailAdmin(router, token)
	body := `{"user_id":5555,"request_id":"synthetic-key","sender":"Server","title":"Update","content":"Hello","overdue_days":7,"items":[{"item_id":10,"num":5}]}`
	request := func(addr, auth, body string) *httptest.ResponseRecorder {
		req := httptest.NewRequest("POST", "/admin/mail", bytes.NewBufferString(body))
		req.RemoteAddr = addr
		req.Header.Set("Authorization", auth)
		req.Header.Set("X-Forwarded-For", "127.0.0.1")
		w := httptest.NewRecorder()
		router.ServeHTTP(w, req)
		return w
	}
	for _, tc := range [][2]string{{"127.0.0.1:1", ""}, {"8.8.8.8:1", "Bearer " + token}} {
		if w := request(tc[0], tc[1], body); w.Code != 401 {
			t.Fatal("unauthorized admin", w.Code)
		}
	}
	for i := 0; i < 2; i++ {
		if w := request("127.0.0.1:1", "Bearer "+token, body); w.Code != 200 {
			t.Fatal(w.Code, w.Body.String())
		}
	}
	rows, err := db.MailDeliveries(5555, 0)
	if err != nil || len(rows) != 1 {
		t.Fatal("delivery not idempotent", rows, err)
	}
	if w := request("127.0.0.1:1", "Bearer "+token, strings.Replace(body, "Hello", "Different", 1)); w.Code != 409 {
		t.Fatal("key conflict accepted")
	}
	if w := request("127.0.0.1:1", "Bearer "+token, strings.Replace(body, `"num":5`, `"num":-5`, 1)); w.Code != 400 {
		t.Fatal("negative gift accepted")
	}
	disabled := gin.New()
	g.RegisterMailAdmin(disabled, "")
	w := httptest.NewRecorder()
	disabled.ServeHTTP(w, httptest.NewRequest("POST", "/admin/mail", nil))
	if w.Code != 404 {
		t.Fatal("empty token did not disable admin")
	}
}
func TestMailClaimPersistenceFailureRollsBack(t *testing.T) {
	mailTestDB(t)
	g := new(Game)
	c := new(captureConn)
	p := &model.Player{UserId: 7777, Conn: c}
	row := queueTestMail(t, "failure-test", p.UserId, &proto.BaseItem{ItemId: 10, Num: 11})
	if err := g.SyncMailbox(p, false); err != nil {
		t.Fatal(err)
	}
	p.Fishing = &model.FishingModel{BestLength: map[uint32]float32{1: float32(math.NaN())}}
	g.OperateMails(p, &alg.GameMsg{PacketHead: &proto.PacketHead{PacketId: 99}, Body: &proto.OperateMailsReq{OperateType: proto.MailOperateType_MailOperateType_CLAIM, MailId: row.ID}})
	if c.bodies[0].(*proto.OperateMailsRsp).Status == 0 || p.Item != nil || p.Mail.Mails[row.ID].MailState != 0 {
		t.Fatal("failed save retained claim or inventory")
	}
	record, err := db.GetOFGameByUserId(p.UserId)
	if err != nil {
		t.Fatal(err)
	}
	restored := new(model.Player)
	if err := json.Unmarshal(record.BinData, restored); err != nil {
		t.Fatal(err)
	}
	if restored.Item != nil || restored.Mail.Mails[row.ID].MailState != 0 {
		t.Fatal("failed claim reached durable state")
	}
}

func TestMailExpiredUnknownAndAtomicBatch(t *testing.T) {
	mailTestDB(t)
	p := &model.Player{UserId: 6666}
	now := time.Now()
	box := p.GetMailModel()
	box.Mails[1] = &proto.MailBriefData{MailId: 1, Sender: "Server", Title: "Expired", SendTime: now.Add(-48 * time.Hour).Unix(), OverdueDay: 1}
	if _, err := p.OperateMail(&proto.OperateMailsReq{OperateType: proto.MailOperateType_MailOperateType_READ, MailId: 1}, now); err == nil {
		t.Fatal("expired mail readable")
	}
	box.Mails[2] = &proto.MailBriefData{MailId: 2, Sender: "Server", Title: "Valid", SendTime: now.Unix(), OverdueDay: 1, Items: []*proto.BaseItem{{ItemId: 10, Num: 3}}}
	box.Mails[3] = &proto.MailBriefData{MailId: 3, Sender: "Server", Title: "Broken", SendTime: now.Unix(), OverdueDay: 1, Items: []*proto.BaseItem{{ItemId: 0xffffffff, Num: 3}}}
	if _, err := p.OperateMail(&proto.OperateMailsReq{OperateType: proto.MailOperateType_MailOperateType_CLAIM_ALL}, now); err == nil {
		t.Fatal("invalid batch accepted")
	}
	if p.Item != nil || box.Mails[2].MailState != 0 {
		t.Fatal("batch partially awarded")
	}
}
