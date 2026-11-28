package sdk

import (
	"encoding/json"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"testing"

	"github.com/gin-gonic/gin"
	"gucooing/lolo/config"
	"gucooing/lolo/gdconf"
)

func TestNoticeDispatchHotPublication(t *testing.T) {
	root := t.TempDir()
	old := config.CONF
	config.CONF = &config.Config{Resources: &config.Resources{DataPath: root, ResourcePath: root}}
	t.Cleanup(func() { config.CONF = old })
	router := gin.New()
	router.GET("/dispatch/get_notice_list", getNoticeList)
	query := func() *httptest.ResponseRecorder {
		r := httptest.NewRecorder()
		router.ServeHTTP(r, httptest.NewRequest("GET", "/dispatch/get_notice_list", nil))
		return r
	}
	if err := gdconf.PublishServerContent(root, root, []byte(`{"notices":[{"noticeId":1,"type":1,"title":"Synthetic notice","content":[{"text":"Local test"}],"afterLoginPopup":true}],"activities":[]}`)); err != nil {
		t.Fatal(err)
	}
	response := query()
	if response.Code != http.StatusOK {
		t.Fatal(response.Body.String())
	}
	var result struct {
		Data       []gdconf.NoticeInfo `json:"data"`
		ServerTime int64               `json:"serverTime"`
	}
	if err := json.Unmarshal(response.Body.Bytes(), &result); err != nil {
		t.Fatal(err)
	}
	if len(result.Data) != 1 || result.Data[0].Title != "Synthetic notice" || !result.Data[0].AfterLoginPopup || result.ServerTime == 0 {
		t.Fatal(response.Body.String())
	}
	if err := gdconf.PublishServerContent(root, root, []byte(`{"notices":[],"activities":[]}`)); err != nil {
		t.Fatal(err)
	}
	response = query()
	if err := json.Unmarshal(response.Body.Bytes(), &result); err != nil {
		t.Fatal(err)
	}
	if len(result.Data) != 0 {
		t.Fatal("publication required restart")
	}
	if err := os.WriteFile(filepath.Join(root, "ServerContent.json"), []byte(`invalid`), 0600); err != nil {
		t.Fatal(err)
	}
	if response = query(); response.Code != http.StatusServiceUnavailable {
		t.Fatal("invalid content returned success")
	}
}
