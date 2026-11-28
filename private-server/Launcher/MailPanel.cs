using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Text;
using System.Windows.Forms;

namespace OverFieldLauncher {
    internal sealed class MailPanel : UserControl {
        readonly OperationsService service;
        readonly TextBox uid=new TextBox(), sender=new TextBox { Text="服务器" }, title=new TextBox(), body=new TextBox { Multiline=true,ScrollBars=ScrollBars.Vertical }, request=new TextBox { ReadOnly=true };
        readonly NumericUpDown days=new NumericUpDown { Minimum=1,Maximum=365,Value=30 };
        readonly DataGridView items=new DataGridView();
        readonly Label result=new Label { AutoSize=true, MaximumSize=new Size(850,0) };
        readonly Button send=new Button { Text="预览并发送",AutoSize=true }, fresh=new Button { Text="生成新投递编号",AutoSize=true }, enable=new Button { Text="启用邮件管理",AutoSize=true };
        internal bool Busy { get; private set; }
        internal MailPanel(OperationsService backend) {
            service=backend;Dock=DockStyle.Fill;AutoScroll=true;Padding=new Padding(16);
            var layout=new TableLayoutPanel { Dock=DockStyle.Top,AutoSize=true,ColumnCount=2 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,125));layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));Controls.Add(layout);
            var hint=new Label { Text="指定玩家 UID 投递邮件。发送成功表示已入队；附件仅支持服务端允许的背包物品。",AutoSize=true,MaximumSize=new Size(800,0) };Row(layout,"发送邮件",hint);
            Row(layout,"接收玩家 UID",uid);Row(layout,"发件人",sender);Row(layout,"标题",title);days.Width=150;Row(layout,"有效天数",days);
            body.Height=130;Row(layout,"正文",body);
            items.Height=155;items.AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill;items.RowHeadersVisible=false;items.AllowUserToResizeRows=false;
            items.Columns.Add("item_id","物品 ID");items.Columns.Add("num","数量（正整数）");Row(layout,"附件（可留空）",items);
            request.Text=Guid.NewGuid().ToString("N");Row(layout,"唯一投递编号",request);
            Row(layout,"重试规则",new Label { Text="结果不明时保持原编号重试，可避免重复投递。发送另一封邮件时生成新编号。",AutoSize=true,MaximumSize=new Size(800,0) });
            var actions=new FlowLayoutPanel { AutoSize=true,Dock=DockStyle.Fill };actions.Controls.AddRange(new Control[]{send,fresh,enable});Row(layout,"操作",actions);Row(layout,"结果",result);
            fresh.Click+=delegate { request.Text=Guid.NewGuid().ToString("N");result.Text="已生成新投递编号。下次发送将作为另一封邮件。"; };
            enable.Click+=delegate { try { result.Text=service.InitializeMail(); } catch(Exception ex) { result.Text=ex.Message; } };
            send.Click+=async delegate {
                if(Busy)return;
                try {
                    string json=BuildRequest();
                    if(MessageBox.Show(this,"接收UID："+uid.Text+"\n标题："+title.Text+"\n发件人："+sender.Text+"\n有效期："+days.Value+"天\n\n附件：\n"+AttachmentPreview()+"\n确认投递这封邮件？","确认邮件内容",MessageBoxButtons.OKCancel,MessageBoxIcon.Question)!=DialogResult.OK)return;
                    Busy=true;send.Enabled=fresh.Enabled=enable.Enabled=false;layout.Enabled=false;result.Text="正在投递，请保留当前编号……";
                    result.Text=await service.SendMail(json);
                } catch(Exception ex) { result.Text=ex.Message; }
                finally { Busy=false;layout.Enabled=true;send.Enabled=fresh.Enabled=enable.Enabled=true; }
            };
        }
        static void Row(TableLayoutPanel layout,string text,Control control) {
            int row=layout.RowCount++;layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.Controls.Add(new Label { Text=text,AutoSize=true,Margin=new Padding(0,8,8,8) },0,row);
            control.Dock=DockStyle.Fill;control.Margin=new Padding(0,5,0,5);layout.Controls.Add(control,1,row);
        }
        string AttachmentPreview() { var rows=new List<string>();foreach(DataGridViewRow row in items.Rows)if(!row.IsNewRow)rows.Add("物品 "+Convert.ToString(row.Cells[0].Value)+" × "+Convert.ToString(row.Cells[1].Value));return rows.Count==0?"无附件\n":String.Join("\n",rows)+"\n"; }
        internal string BuildRequest() {
            items.EndEdit();uint user;
            if(!UInt32.TryParse(uid.Text.Trim(),out user)||user==0)throw new Exception("请填写有效的游戏 UID。");
            if(String.IsNullOrWhiteSpace(sender.Text)||Encoding.UTF8.GetByteCount(sender.Text)>100)throw new Exception("发件人必填，最多100 UTF-8字节（约33个汉字）。");
            if(String.IsNullOrWhiteSpace(title.Text)||Encoding.UTF8.GetByteCount(title.Text)>300)throw new Exception("标题必填，最多300 UTF-8字节（约100个汉字）。");
            if(Encoding.UTF8.GetByteCount(body.Text)>16000)throw new Exception("正文最多16000 UTF-8字节。");
            var attachments=new List<object>();
            foreach(DataGridViewRow row in items.Rows) {
                if(row.IsNewRow)continue;uint id;long count;
                if(!UInt32.TryParse(Convert.ToString(row.Cells[0].Value),out id)||id==0||!Int64.TryParse(Convert.ToString(row.Cells[1].Value),NumberStyles.None,CultureInfo.InvariantCulture,out count)||count<=0||count>1000000000)throw new Exception("附件请填写物品ID与1到10亿的整数数量；空行请删除。");
                attachments.Add(new Dictionary<string,object>{{"item_id",id},{"num",count}});
            }
            if(attachments.Count>100)throw new Exception("附件最多100项。");
            return OperationsService.Json().Serialize(new Dictionary<string,object>{{"user_id",user},{"request_id",request.Text},{"sender",sender.Text},{"title",title.Text},{"content",body.Text},{"overdue_days",(int)days.Value},{"items",attachments}});
        }
    }
}
