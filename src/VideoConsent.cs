// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Drawing;
using System.Windows.Forms;
using System.Threading;

namespace AIWhale {
    internal static class VideoConsent {
        internal static bool Ask(VideoInput input,VideoQuote quote,CancellationToken cancel){
            if(cancel.IsCancellationRequested || !Environment.UserInteractive)return false;
            using(var dialog=Build(input,quote))
            using(var clock=new System.Windows.Forms.Timer{Interval=300}){
                var until=DateTime.UtcNow.AddSeconds(90);
                var decline=(Button)dialog.CancelButton;
                clock.Tick+=(s,e)=>{
                    int seconds=(int)Math.Ceiling((until-DateTime.UtcNow).TotalSeconds);
                    if(seconds<=0 || cancel.IsCancellationRequested){dialog.DialogResult=DialogResult.Cancel;dialog.Close();}
                    else decline.Text="取消（"+seconds+" 秒）";
                };
                dialog.Shown+=(s,e)=>{decline.Focus();clock.Start();};
                var result=dialog.ShowDialog();
                return result==DialogResult.OK && !cancel.IsCancellationRequested && DateTime.UtcNow<until;
            }
        }

        internal static Form Build(VideoInput input,VideoQuote quote){
            var dark=Color.FromArgb(28,43,66);
            var blue=Color.FromArgb(28,92,211);
            float scale;
            using(var gfx=Graphics.FromHwnd(IntPtr.Zero))scale=Math.Max(1f,gfx.DpiX/96f);
            Func<int,int> px=n=>(int)Math.Ceiling(n*scale);
            var dialog=new Form{Text="AI Whale  ·  核对视频费用",BackColor=Color.White,ForeColor=dark,
                StartPosition=FormStartPosition.CenterScreen,ClientSize=new Size(px(566),px(425)),MinimumSize=new Size(px(462),px(384)),
                MaximizeBox=false,MinimizeBox=false,ShowIcon=false,ShowInTaskbar=true,TopMost=true,
                AutoScaleMode=AutoScaleMode.None,Font=new Font("Microsoft YaHei UI",10f)};
            dialog.SuspendLayout();
            dialog.AutoScroll=true;
            var sheet=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new Padding(px(24),px(19),px(24),px(20)),ColumnCount=1,RowCount=8,AutoScroll=true};
            sheet.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            for(int i=0;i<8;i++)sheet.RowStyles.Add(new RowStyle(i==3?SizeType.Percent:SizeType.AutoSize,100));
            Action<int,string,float,Color,bool> row=(index,text,size,color,bold)=>{
                var label=new Label{Text=text,AutoSize=true,UseMnemonic=false,ForeColor=color,
                    Font=new Font("Microsoft YaHei UI",size,bold?FontStyle.Bold:FontStyle.Regular),Dock=DockStyle.Top,
                    Margin=new Padding(0,0,0,px(8))};
                sheet.Controls.Add(label,0,index);
            };
            row(0,"确认生成这条视频？",15f,dark,true);
            row(1,input.Summary,10f,blue,true);
            row(2,"将发送给视频渠道的提示词",9f,Color.DimGray,false);
            sheet.Controls.Add(new TextBox{Text=input.Prompt,ReadOnly=true,Multiline=true,BackColor=Color.FromArgb(245,248,253),
                ForeColor=dark,Dock=DockStyle.Fill,ScrollBars=ScrollBars.Vertical,BorderStyle=BorderStyle.FixedSingle,
                MinimumSize=new Size(80,px(65)),Margin=new Padding(1,0,1,px(12)),AccessibleName="完整提示词"},0,3);
            row(4,quote.Detail,10.5f,dark,true);
            row(5,"实际费用可能高于预估，余额不足时需补款。提交后不能取消，失败会解冻。",9.5f,Color.FromArgb(147,74,11),false);
            row(6,"保存位置  "+(quote.Destination??VideoDownload.OutputRoot())+"\r\n设备 "+quote.device_id+"  ·  仅确认本条视频。关闭窗口会取消。",9f,Color.DimGray,false);
            var bar=new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Fill,FlowDirection=FlowDirection.RightToLeft,WrapContents=false,Margin=Padding.Empty};
            var accept=new Button{Text="确认并提交",DialogResult=DialogResult.OK,Width=px(136),Height=px(40),BackColor=blue,
                ForeColor=Color.White,FlatStyle=FlatStyle.Flat,Margin=new Padding(px(8),px(5),0,0),TabIndex=1};
            accept.FlatAppearance.BorderSize=0;
            var decline=new Button{Text="取消（90 秒）",DialogResult=DialogResult.Cancel,Width=px(136),Height=px(40),BackColor=Color.White,
                ForeColor=dark,FlatStyle=FlatStyle.Flat,Margin=new Padding(0,px(5),0,0),TabIndex=0};
            decline.FlatAppearance.BorderColor=Color.Silver;
            bar.Controls.Add(accept);bar.Controls.Add(decline);sheet.Controls.Add(bar,0,7);
            dialog.Controls.Add(sheet);
            dialog.CancelButton=decline;
            dialog.ActiveControl=decline;
            dialog.ResumeLayout(true);
            var area=Screen.FromPoint(Cursor.Position).WorkingArea;
            dialog.MinimumSize=new Size(Math.Min(dialog.MinimumSize.Width,area.Width-16),Math.Min(dialog.MinimumSize.Height,area.Height-16));
            dialog.Size=new Size(Math.Min(dialog.Width,area.Width-16),Math.Min(dialog.Height,area.Height-16));
            // Long project names must grow the scrollable content, never
            // cover the prompt or push a fee confirmation over another row.
            Action fit=()=>{
                int fixedRows=sheet.Padding.Vertical;
                foreach(Control c in sheet.Controls){
                    if(c is TextBox)continue;
                    fixedRows+=c.GetPreferredSize(new Size(Math.Max(100,dialog.ClientSize.Width-sheet.Padding.Horizontal-px(20)),0)).Height+c.Margin.Vertical;
                }
                sheet.MinimumSize=new Size(0,fixedRows+px(80));
            };
            dialog.Shown+=(s,e)=>fit();
            dialog.Resize+=(s,e)=>fit();
            return dialog;
        }
    }
}