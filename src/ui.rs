slint::slint! {
#[edition = "1.19"]
#[include_path = "src"]
import { ScrollView, ListView, AboutSlint, ComboBox } from "std-widgets.slint";
export struct Row { picture:image, has-picture:bool, jump:bool, playlist:bool, id:int, title:string, info:string, action:string, status:string, progress:float }
import { Label, Muted, SymbolButton, Btn, Link, CountLabel, Field, Tick, ChoiceLine, ToolLink, Card, Hints, Setting, NavItem, OptionStrip, SwitchRow } from "ui/controls.slint";
import { SignInPanel } from "ui/sign-in.slint";
export component App inherits Window{

 in property<bool> custom-caption:false;
 in property<bool> maximized-frame:false;
 callback window-command(int);
 property<length> caption-height:36px;
 in-out property<int> section;
 pure callback settings-error(string,bool,string)->string;
 out property<string> warning:root.settings ? root.settings-error(root.rate,root.subs,root.lang) : "";
 function page(n:int) {
    root.section=n;
    root.edit-setting="";
    Hints.detail="";
 }
 property<int> nav-request:0;
 // A button that removes itself takes the keyboard with it, so pressing one gives it to the section list.
 property<int> handover:Hints.handover;
 changed handover=>{if root.settings{root.nav-request+=1;}}
 changed warning=>{if root.warning!=""{root.msg="";}}
 changed settings=>{if !root.settings{keys.focus();}}
 in-out property<int> frequency:24;
 in-out property<bool> restart-ready;
 in-out property<bool> restarting;
 in-out property<bool> installed;
 in-out property<bool> updating;
 in-out property<string> release-status;
 in-out property<string> engine-state:"Reading version…";
 in-out property<string> ff-state:"Reading version…";
 in-out property<string> deno-state:"Reading version…";
 in-out property<[string]> browsers;
 in-out property<string> edit-setting;
 function toggle-setting(which:string){root.edit-setting=root.edit-setting==which ? "" : which;}

 in-out property<string> release:"0.10.0 Preview";
 title:"The Grabber";background:#0f0f0f;default-font-family:"Segoe UI";
 preferred-width:880px;preferred-height:835px;min-width:680px;min-height:500px;
 in-out property<string> link;
 in-out property<string> choosing;
 changed ready=>{if !root.ready {root.choosing="";}}
 in-out property<string> query;
 property<bool> search-focused;
 property<int> focus-request:0;
 in-out property<string> msg;
 in-out property<[string]> sizes:["Best","4320p","2160p","1440p","1080p","720p","480p","360p","240p","144p","Audio"];
 in-out property<[string]> tracks;
 in-out property<string> quality;
 in-out property<string> format;
 in-out property<string> dir;
 in-out property<string> sound;
 in-out property<string> rate;
 in-out property<string> lang;
 in-out property<string> names;
 in-out property<string> bitrate;
 in-out property<string> start;
 in-out property<string> end;
 in-out property<int> parallel;
 in-out property<bool> subs;
 in-out property<bool> sponsors;
 in-out property<bool> settings;
 in-out property<bool> extra;
 in-out property<bool> busy;
 in-out property<bool> access;
 in-out property<bool> login-step;
 in-out property<bool> login-options;
 in-out property<string> destination;
 changed access=>{if !root.access {root.login-step=false;root.login-options=false;}}
 in-out property<bool> separate:true;
 in-out property<string> connection;
 in-out property<string> browser-name:"firefox";
 in-out property<bool> new-only;
 in-out property<bool> list;
 in-out property<bool> ready;
 in-out property<bool> can-undo;
 in-out property<bool> search;
 in-out property<image> cover;
 in-out property<bool> has-cover;
 in-out property<string> heading;
 in-out property<string> subheading;
 in-out property<string> follow-label;
 in-out property<int> chosen;
 in-out property<int> count;
 in-out property<float> total;
 in-out property<[Row]> jobs;
 in-out property<[Row]> entries;
 in-out property<[Row]> follows;
 in-out property<[Row]> sites;
 in-out property<[Row]> blocked;
 in-out property<bool> connected;
 callback act(string,int);
 callback pick(string);
 callback inspect();
 callback changed();
 callback filter();
 callback drop-row(int,int);
 in-out property<int> page-no:1;
 in-out property<int> pages:1;
 in-out property<int> matches;
 in-out property<bool> checking-lists;
 in-out property<int> previous;
 in-out property<int> completed;
 in-out property<int> grabbing;
 in-out property<int> failed;
 in-out property<bool> can-pause;
 in-out property<bool> can-resume;
 in-out property<string> queue-note;
 property<bool> bulk:(matches>1 && (can-pause || can-resume)) || failed>0 || completed>0;
 in-out property<string> kind:"All";
 in-out property<string> transfer;
 property<int> more-row:-1;
 in-out property<int> drag-index:-1;
 property<float> zoom:max(1,min(2.6,min(self.width / 1080px,self.height / 775px)));
 out property<bool> compact:access || ready || extra || busy || search || count>0;
 callback expand-window();
 changed compact=>{ if self.compact { root.expand-window(); } }
 in property<bool> motion:true;
 property<float> landing:compact ? 0 : 1;
 animate landing { duration:root.motion ? 300ms : 0ms;easing:ease-out; }
 // The idle mark, underline and link field share a width and a height budget.
 property<length> idle-width:min(self.width * 0.86, self.height * 1.58, 2860px);
 property<length> idle-size:idle-width / 5.34;
 property<float> idle-scale:max(1,min(3.2,idle-width / 757px));
 property<length> column:710px * zoom + (idle-width - 710px * zoom) * landing;
 property<float> input-scale:zoom + (1.52 * idle-scale - zoom) * landing;
 property<length> bar-height:50px * input-scale;
 property<bool> dense:ready || access || (self.height < 680px && compact);
 // Animate only state changes. Pixel sizes must follow the current viewport on every frame.
 property<length> working-size:(dense ? 34px : 48px) * zoom;
 property<length> size:working-size + (idle-size - working-size) * landing;
 property<float> progress:total<0 ? 1 : min(1,total);
 animate progress{duration:root.motion ? 250ms : 0ms;}
 keys:=FocusScope{ x:0px; y:0px; width:root.width; height:root.height;
 focus-gained=>{if root.settings{root.nav-request+=1;}}
 key-pressed(e)=>{
 if root.settings && e.text!=Key.Escape && !(e.modifiers.control && e.text==","){return reject;}
 if e.modifiers.control && e.text=="," {root.act("settings",0);return accept;}
 if e.text==Key.Escape && !root.settings && root.choosing!="" {root.choosing="";return accept;}
 if e.text==Key.Escape && !root.settings && root.extra && !root.access {root.extra=false;return accept;}
 if e.modifiers.control && e.text=="v" && !root.search-focused {root.act("paste-links",0);link-box.focus();return accept;}
 if e.modifiers.control && e.text=="z" && root.can-undo && !root.search-focused && !(link-box.focused && root.link!="") { root.act("undo",0);return accept;}
 if e.modifiers.control && e.text=="f" {root.search=true;root.focus-request+=1;return accept;}
 if e.text==Key.Escape{if root.settings{root.act("settings",0);}else if root.search-focused {
 if root.query!="" {root.query="";root.page-no=1;root.filter();}else{root.search=false;link-box.focus();}
 }else if root.access{root.access=false;}else{root.act("clear",0);link-box.focus();}return accept;}
 return reject;
 }
 FocusScope{enabled:!root.settings;width:root.width;height:root.height;
 ScrollView{y:root.caption-height;width:root.width;height:root.height - root.caption-height;horizontal-scrollbar-policy:always-off;
 VerticalLayout{min-height:root.height - root.caption-height;
 padding-left:max((18px * root.zoom),(parent.width - root.column)/2);padding-right:max((18px * root.zoom),(parent.width - root.column)/2);
 padding-top:10px * root.zoom;padding-bottom:12px * root.zoom;spacing:(root.dense ? 6px : 10px) * root.zoom;
 Rectangle{
 property<length> offset:root.landing * max(0px,(root.height - root.idle-size * 1.48 - 76px * root.idle-scale)/2 - 15px * root.zoom - root.caption-height);
 height:root.size * 1.48 + self.offset;
 Rectangle{y:parent.offset;height:root.size * 1.48;width:parent.width;
 Label{y:(0px * root.zoom);x:(0px * root.zoom);width:parent.width;text:"T   H   E";font-size:root.size * 0.17;font-weight:300;height:root.size * 0.2;horizontal-alignment:center;}
 HorizontalLayout{
 y:root.size * 0.1;height:root.size * 1.1;alignment:center;spacing:(0px * root.zoom);
 for letter[i] in ["G","R","A","B","B","E","R"]:Text{
 text:letter;font-family:"Segoe UI Black";font-weight:900;font-size:root.size;color:[#ff9c48,#ff9048,#ff8549,#ff774c,#ff6d50,#ff6059,#ff545e][i];vertical-alignment:center;
 }
 }
 Rectangle{width:root.size * 4.92;x:(parent.width - self.width)/2;y:root.size * 1.27;height:3px * root.zoom + (6px * root.idle-scale - 3px * root.zoom) * root.landing;border-radius:(3px * root.zoom);background:#2b2b2b;
 Rectangle{x:(0px * root.zoom);height:parent.height;border-radius:(3px * root.zoom);width:parent.width * root.progress;background:@linear-gradient(90deg,#ff9c48,#ff545e);}
 }
 }
 }
 Rectangle{height:root.bar-height;border-width:(1px * root.zoom);border-radius:(11px + 5px * root.landing) * root.zoom;border-color:link-box.focused ? #ff754f : #3b3b3b;background:#191919;
 HorizontalLayout{padding-left:(2px * root.zoom);padding-right:(7px * root.zoom);spacing:(3px * root.zoom);
 link-box:=Field{factor:root.input-scale;init=>{self.focus();}border-width:(0px * root.zoom);background:transparent;height:root.bar-height;value <=> root.link;hint:"Paste a link here";submit=>{if root.ready && !root.access && root.chosen>0 {root.act("download",0);}else if !root.ready && !root.busy {root.inspect();}}changed=>{root.changed();}}
 if root.link!="":SymbolButton{factor:root.input-scale;name:"Clear link";glyph:"\u{e711}";click=>{root.act("clear",0);}}
 if !root.ready:SymbolButton{factor:root.input-scale;name:root.busy ? "Stop reading" : root.link=="" ? "Paste link" : "Read link";glyph:root.busy ? "\u{e71a}" : root.link=="" ? "\u{e77f}" : "\u{e72a}";loud:true;click=>{root.inspect();}}
 }}
 if !root.settings && root.msg!="":HorizontalLayout{height:(36px * root.zoom);spacing:(8px * root.zoom);
 Muted{font-size:13px * root.zoom;text:root.msg;horizontal-stretch:1;color:#ffb284;wrap:word-wrap;}
 SymbolButton{factor:root.zoom;name:"Dismiss";glyph:"\u{e711}";click=>{root.msg="";}}
 }
 if root.access && !root.settings:SignInPanel{
 factor:root.zoom;has-link:root.link!="";browser-name <=> root.browser-name;
 separate <=> root.separate;browsers:root.browsers;
 launched <=> root.login-step;advanced <=> root.login-options;
 cancel=>{root.access=false;link-box.focus();}
 action(which)=>{root.act(which,0);}
 }
 if !root.access && root.ready:Rectangle{
 property<float> factor:root.zoom;
 property<length> list-height:root.list ? min(root.height<650px ? 2 : 4,root.entries.length) * 35px * factor : 0px;
 property<length> details-height:root.choosing=="quality" ? (root.sizes.length>7 ? 77px : 42px) * factor : root.choosing=="format" ? 42px * factor : root.extra ? (root.subs ? 98px : 54px) * factor : 0px;
 height:158px * factor + list-height + details-height;
 background:#171717;border-radius:12px * factor;
 VerticalLayout{padding-left:14px * root.zoom;padding-right:14px * root.zoom;padding-top:8px * root.zoom;padding-bottom:8px * root.zoom;
 HorizontalLayout{height:58px * root.zoom;spacing:8px * root.zoom;padding-left:6px * root.zoom;
 if root.has-cover && !root.list:Image{width:88px * root.zoom;height:50px * root.zoom;source:root.cover;image-fit:ImageFit.cover;}
 VerticalLayout{horizontal-stretch:1;alignment:center;
 Label{text:root.heading;font-weight:650;font-size:18px * root.zoom;height:25px * root.zoom;}
 Muted{text:root.list ? root.chosen+" of "+root.entries.length+" selected" : root.subheading;font-size:13px * root.zoom;height:20px * root.zoom;}}
 if root.list:ToolLink{factor:root.zoom;label:root.chosen==root.entries.length ? "Deselect all" : "Select all";activate=>{root.act(root.chosen==root.entries.length ? "none" : "all",0);}}
 if root.list:ToolLink{factor:root.zoom;label:"New only";selected:root.new-only;activate=>{root.act("new",0);}}
 if root.list && root.follow-label!="":ToolLink{factor:root.zoom;icon:root.follow-label=="Follow" ? "\u{e710}" : "\u{e73e}";label:root.follow-label;selected:root.follow-label!="Follow";activate=>{root.act("follow",0);}}
 if !root.list && root.previous>0:ToolLink{factor:root.zoom;label:"Show previous file";activate=>{root.act("previous",0);}}
 }
 if root.list:ListView{height:min(root.height<650px ? 2 : 4,root.entries.length) * 35px * root.zoom;
 for e in root.entries:ChoiceLine{factor:root.zoom;label:e.title;detail:e.info;checked:e.status=="✓";activate=>{root.act("select",e.id);}}
 }
 Rectangle{height:8px * root.zoom;}
 Rectangle{height:1px;background:#323232;}
 if root.choosing=="quality":VerticalLayout{alignment:center;
 for line in [0,1]:HorizontalLayout{height:line==0 || root.sizes.length>7 ? 35px * root.zoom : 0px;alignment:LayoutAlignment.start;spacing:6px * root.zoom;
 for col in [0,1,2,3,4,5,6]:Rectangle{width:80px * root.zoom;
 if line*7+col<root.sizes.length:Link{factor:root.zoom;width:80px * root.zoom;label:root.sizes[line*7+col];accent:root.sizes[line*7+col]==root.quality;click=>{root.pick(root.sizes[line*7+col]);root.choosing="";}}}
 }}
 if root.choosing=="format":HorizontalLayout{height:42px * root.zoom;padding-top:6px * root.zoom;alignment:LayoutAlignment.start;spacing:14px * root.zoom;
 for f[i] in ["MP4","WebM","Original"]:Link{factor:root.zoom;label:root.quality=="Audio" ? (i==0 ? "MP3" : i==1 ? "M4A" : "Original") : f;accent:i==0 ? root.format=="MP4" || root.format=="MP3" : i==1 ? root.format=="WEBM" || root.format=="M4A" : root.format=="ORIG";click=>{root.act("set-format",i);root.choosing="";}}}
 if root.choosing=="" && root.extra:HorizontalLayout{height:54px * root.zoom;spacing:8px * root.zoom;padding-top:8px * root.zoom;padding-bottom:8px * root.zoom;padding-left:6px * root.zoom;
 Label{font-family:"Segoe MDL2 Assets";font-size:16px * root.zoom;text:"\u{e8c6}";width:21px * root.zoom;color:#afafaf;}
 Field{factor:root.zoom;hint:"Start  0:00";value <=> root.start;}
 Muted{text:"–";font-size:15px * root.zoom;}
 Field{factor:root.zoom;hint:"End";value <=> root.end;}
 Rectangle{width:10px * root.zoom;}
 ChoiceLine{factor:root.zoom;width:111px * root.zoom;label:"Subtitles";checked:root.subs;activate=>{root.subs=!root.subs;}}
 ChoiceLine{factor:root.zoom;width:155px * root.zoom;label:"Skip sponsors";checked:root.sponsors;activate=>{root.sponsors=!root.sponsors;}}
 }
 if root.choosing=="" && root.extra && root.subs:HorizontalLayout{height:44px * root.zoom;spacing:10px * root.zoom;padding-left:6px * root.zoom;
 Muted{text:"Subtitle language";font-size:13px * root.zoom;}
 Field{factor:root.zoom;width:108px * root.zoom;value <=> root.lang;hint:"en";}Rectangle{horizontal-stretch:1;}
 if root.tracks.length>0:ComboBox{model:root.tracks;current-value:root.lang;selected(value)=>{root.lang=value;}}}
 HorizontalLayout{height:49px * root.zoom;spacing:6px * root.zoom;padding-top:9px * root.zoom;
 ToolLink{factor:root.zoom;label:root.quality;more:true;selected:root.choosing=="quality";activate=>{root.choosing=root.choosing=="quality" ? "" : "quality";}}
 ToolLink{factor:root.zoom;label:root.format=="ORIG" ? "Original" : root.format=="WEBM" ? "WebM" : root.format;more:true;selected:root.choosing=="format";activate=>{root.choosing=root.choosing=="format" ? "" : "format";}}
 Rectangle{width:11px * root.zoom;Rectangle{x:5px * root.zoom;y:10px * root.zoom;height:20px * root.zoom;width:1px;background:#3a3a3a;}}
 ToolLink{factor:root.zoom;icon:"folder";label:"Save to…";activate=>{root.act("folder",root.quality=="Audio" ? 1 : 0);}}
 ToolLink{factor:root.zoom;icon:"\u{e9e9}";label:"Options";selected:root.extra || root.subs || root.sponsors || root.start!="" || root.end!="";activate=>{root.extra=root.choosing!="" || !root.extra;root.choosing="";}}
 Rectangle{horizontal-stretch:1;}
 if root.chosen>0:Btn{factor:root.zoom;height:40px * root.zoom;label:root.list ? "Download "+root.chosen : "Download";hot:true;click=>{root.act("download",0);}}
 if root.chosen==0:Muted{font-size:13px * root.zoom;text:"Select a video";}
 }
 HorizontalLayout{padding-left:8px * root.zoom;height:26px * root.zoom;spacing:10px * root.zoom;
 Muted{text:"Saving to";font-size:12px * root.zoom;}
 Muted{text:root.destination;font-size:12px * root.zoom;horizontal-stretch:1;color:#cecece;}
 }
 }}
 if root.count>0 && root.dense:HorizontalLayout{height:32px * root.zoom;spacing:9px * root.zoom;
 Label{font-size:14px * root.zoom;font-weight:650;text:"Downloads   "+root.matches;}
 Muted{horizontal-stretch:1;font-size:13px * root.zoom;text:root.transfer!="" ? root.transfer : root.queue-note;}
 if root.count>3 && !root.search:SymbolButton{factor:root.zoom;name:"Search downloads";glyph:"\u{e721}";click=>{root.search=true;root.focus-request+=1;}}
 if root.matches>1 && root.can-pause:SymbolButton{factor:root.zoom;name:"Pause all";glyph:"pause";click=>{root.act("pause",0);}}
 if root.matches>1 && root.can-resume:SymbolButton{factor:root.zoom;name:"Resume all";glyph:"play";click=>{root.act("resume",0);}}
 if root.failed>1:SymbolButton{factor:root.zoom;name:"Retry failed";glyph:"\u{e72c}";click=>{root.act("retry",0);}}
 if root.completed+root.failed>0:SymbolButton{factor:root.zoom;name:"Clear finished and failed downloads";glyph:"sweep";click=>{root.act("clean",0);}}
 }
 if root.count>0 && !root.dense:VerticalLayout{spacing:(3px * root.zoom);
 HorizontalLayout{alignment:center;height:(38px * root.zoom);spacing:(9px * root.zoom);
 if root.completed==0 && root.grabbing==0:CountLabel{factor:root.zoom;text:"DOWNLOADS";}
 if root.completed>0:CountLabel{factor:root.zoom;text:root.completed;color:#ff8157;}
 if root.completed>0:CountLabel{factor:root.zoom;text:"GRABBED";}
 if root.completed>0 && root.grabbing>0:CountLabel{factor:root.zoom;text:"·";color:#afafaf;}
 if root.grabbing>0:CountLabel{factor:root.zoom;text:root.grabbing;color:#ff8157;}
 if root.grabbing>0:CountLabel{factor:root.zoom;text:"GRABBING";}
 }
 if root.bulk:HorizontalLayout{alignment:center;height:(30px * root.zoom);spacing:(8px * root.zoom);
 if root.matches>1 && root.can-pause:Link{factor:root.zoom;label:"Pause all";click=>{root.act("pause",0);}}
 if root.matches>1 && root.can-resume:Link{factor:root.zoom;label:"Resume all";click=>{root.act("resume",0);}}
 if root.failed>1:Link{factor:root.zoom;label:"Try all again";click=>{root.act("retry",0);}}
 if root.completed+root.failed>0:SymbolButton{factor:root.zoom;name:"Clear finished and failed downloads";glyph:"sweep";click=>{root.act("clean",0);}}
 }
 if root.transfer!="":Label{height:(23px * root.zoom);text:root.transfer;color:#ff845a;font-size:(16px * root.zoom);font-weight:700;horizontal-alignment:center;}
 if root.queue-note!="":Muted{font-size:13px * root.zoom;height:(21px * root.zoom);text:root.queue-note;horizontal-alignment:center;}
 }
 if root.pages>1:HorizontalLayout{height:(36px * root.zoom);alignment:center;spacing:(8px * root.zoom);
 if root.pages>1:SymbolButton{factor:root.zoom;name:"Previous page";glyph:"\u{e76b}";click=>{root.page-no=max(1,root.page-no - 1);root.filter();}}
 if root.pages>1:Label{text:"Page "+root.page-no+" of "+root.pages;}
 if root.pages>1:SymbolButton{factor:root.zoom;name:"Next page";glyph:"\u{e76c}";click=>{root.page-no=min(root.pages,root.page-no + 1);root.filter();}}}
 if (root.search || (root.count>3 && !root.dense) || root.query!="" || root.kind!="All"):HorizontalLayout{height:(38px * root.zoom);spacing:(10px * root.zoom);
 Field{factor:root.zoom;property<int> request:root.focus-request;changed request=>{self.focus();}init=>{if root.search{self.focus();}}changed focused=>{root.search-focused=self.focused;}hint:"Search downloads";value <=> root.query;changed=>{root.page-no=1;root.filter();}}
 if root.kind!="All" || root.query!="":Muted{font-size:13px * root.zoom;text:root.matches+" of "+root.count;}
 ComboBox{width:(148px * root.zoom);model:["All statuses","Active","Waiting","Paused","Done","Failed"];current-value:root.kind=="All" ? "All statuses" : root.kind;selected(mode)=>{root.kind=mode=="All statuses" ? "All" : mode;root.page-no=1;root.filter();}}
 }
 if root.count>0 && root.jobs.length==0:Muted{font-size:13px * root.zoom;text:"No matching downloads";height:(32px * root.zoom);}
 if root.count==0:Rectangle{vertical-stretch:1;}
 if root.count>0:ListView{min-height:88px * root.zoom;vertical-stretch:1;
 for job[index] in root.jobs:Rectangle{
 property<bool> expanded:root.more-row==job.id;


 height:74px * root.zoom + (expanded ? (39px * root.zoom) : (0px * root.zoom));
 background:root.drag-index==index ? #392a24 : #171717;
 Rectangle{x:(0px * root.zoom);y:(0px * root.zoom);width:parent.width;height:(1px * root.zoom);background:#303030;}
 TouchArea{pointer-event(e)=>{if e.kind==PointerEventKind.down && e.button==PointerEventButton.right{root.more-row=root.more-row==job.id ? -1 : job.id;}}}
 HorizontalLayout{x:(0px * root.zoom);y:(0px * root.zoom);width:parent.width;height:74px * root.zoom;padding-left:(16px * root.zoom);padding-right:(10px * root.zoom);spacing:(14px * root.zoom);
 Rectangle{width:84px * root.zoom;Rectangle{x:(0px * root.zoom);y:(parent.height - self.height)/2;width:parent.width;height:47px * root.zoom;background:#232323;border-radius:(6px * root.zoom);clip:true;
 if job.has-picture:Image{source:job.picture;image-fit:ImageFit.cover;}
 if !job.has-picture:Label{font-family:"Segoe MDL2 Assets";text:job.status=="Failed" ? "\u{e7ba}" : job.status=="Done" || job.status=="Browser" ? "\u{e73e}" : job.status=="Running" ? "\u{e896}" : "\u{e714}";color:job.status=="Failed" ? #ffa174 : job.status=="Done" || job.status=="Browser" ? #76dcb0 : #909090;horizontal-alignment:center;font-size:(18px * root.zoom);}
 if job.status=="Paused" || job.status=="Queued":Rectangle{x:(0px * root.zoom);y:(parent.height - self.height)/2;width:(23px * root.zoom);height:(35px * root.zoom);background:#171717cc;border-radius:(5px * root.zoom);
 Label{text:"⠿";horizontal-alignment:center;font-size:(17px * root.zoom);}
 TouchArea{mouse-cursor:move;
 moved=>{if self.pressed{root.drag-index=max(0,min(root.jobs.length - 1,index+round((self.mouse-y - self.pressed-y)/(74px * root.zoom))));}}
 pointer-event(e)=>{if e.kind==PointerEventKind.up && root.drag-index>=0{root.drop-row(job.id,root.jobs[root.drag-index].id);root.drag-index=-1;}if e.kind==PointerEventKind.cancel{root.drag-index=-1;}}
 }}
 }}
 VerticalLayout{spacing:(3px * root.zoom);horizontal-stretch:1;alignment:center;
 Label{font-size:15px * root.zoom;text:job.title;font-weight:600;}
 Muted{font-size:13px * root.zoom;text:job.info;color:job.status=="Failed" ? #ffac73 : #afafaf;}
 if job.status=="Running":Rectangle{height:(4px * root.zoom);background:#333;border-radius:(2px * root.zoom);
 Rectangle{x:(0px * root.zoom);property<float> fraction:max(0,min(1,job.progress));width:parent.width * self.fraction;height:(4px * root.zoom);border-radius:(2px * root.zoom);background:@linear-gradient(90deg,#ff9c48,#ff545e);animate fraction{duration:root.motion ? 200ms : 0ms;}}}
 }
 HorizontalLayout{spacing:(2px * root.zoom);
 if job.jump:SymbolButton{factor:root.zoom;name:"Start next";glyph:"\u{e74a}";click=>{root.act("next",job.id);}}
 SymbolButton{factor:root.zoom;name:job.action=="Open" ? "Play" : job.action;loud:job.action!="Pause";
 glyph:job.action=="Pause" ? "pause" : job.action=="Retry" ? "\u{e72c}" : job.action=="Sign in" ? "\u{e77b}" : job.action=="Review" ? "\u{e8fd}" : "play";
 click=>{root.act(job.action=="Sign in" ? "signin-row" : "row",job.id);}}
 if job.status=="Done" || job.status=="Browser":SymbolButton{factor:root.zoom;name:"Show in folder";glyph:"folder";click=>{root.act("show",job.id);}}
 SymbolButton{factor:root.zoom;name:"More actions";glyph:"\u{e712}";click=>{root.more-row=root.more-row==job.id ? -1 : job.id;}}
 SymbolButton{factor:root.zoom;name:job.status=="Running" || job.status=="Queued" ? "Cancel download" : "Remove from history";glyph:"\u{e711}";click=>{root.act("remove",job.id);}}
 }
 }
 if expanded:HorizontalLayout{x:(0px * root.zoom);y:74px * root.zoom;width:parent.width;height:(32px * root.zoom);alignment:LayoutAlignment.end;padding-right:(12px * root.zoom);spacing:(2px * root.zoom);
 if job.status!="Browser":Link{factor:root.zoom;label:"Copy link";click=>{root.act("copy",job.id);}}
 if job.status!="Browser":Link{factor:root.zoom;label:"Open page";click=>{root.act("page",job.id);}}
 if job.status!="Browser":Link{factor:root.zoom;label:"Read again";click=>{root.act("again",job.id);}}
 if job.status=="Queued":Link{factor:root.zoom;label:"Start last";click=>{root.act("last",job.id);}}
 if job.action=="Sign in":Link{factor:root.zoom;label:"Retry";click=>{root.act("row",job.id);}}
 if job.status=="Failed":Link{factor:root.zoom;label:"Details";click=>{root.act("details",job.id);}}
 if job.playlist && job.status=="Failed":Link{factor:root.zoom;label:"Retry list";click=>{root.act("list-retry",job.id);}}
 if job.status=="Done" || job.status=="Browser":Link{factor:root.zoom;label:"Copy file";click=>{root.act("copy-file",job.id);}}
 }
 }
 }
 }
 }
 }
 if root.settings:Rectangle {
    init=>{downloads.focus();Hints.detail="";self.revealed=true;}
    // Tab goes round from the last control to the gear, then to the open section, never to the page behind.
    property<int> nav-request:root.nav-request;
    changed nav-request=>{
        if root.section==1{downloads.focus();}else if root.section==4{media.focus();}else if root.section==2{browser.focus();}else if root.section==3{following.focus();}else{application.focus();}
    }
    property<bool> revealed:false;
    opacity:revealed ? 1 : 0;animate opacity{duration:130ms;}
    width:root.width;height:root.height;background:#000000ba;
    TouchArea{clicked=>{root.act("settings",0);}}
    sheet:=Rectangle {
        width:min(752px,root.width - 36px);height:min(root.height - 58px,488px);
        x:(parent.width - self.width)/2;y:max(46px,(parent.height - self.height)/2);
        border-radius:12px;background:#0f0f0f;border-width:1px;border-color:#383838;
        TouchArea{}
        FocusScope{x:0px;y:0px;width:1px;height:1px;focus-gained=>{gear.focus();}}
        HorizontalLayout {
            padding:1px;
            Rectangle {
                width:166px;background:#161616;border-radius:11px;
                VerticalLayout {
                    padding:9px;spacing:3px;
                    Label {height:54px;text:"  Settings";font-size:22px;font-weight:650;}
                    downloads:=NavItem {title:"Downloads";icon:"\u{e896}";chosen:root.section==1;click=>{root.page(1);}move(d)=>{if d>0{media.focus();root.page(4);}else{application.focus();root.page(0);}}}
                    media:=NavItem {title:"Files & media";icon:"\u{e8a5}";chosen:root.section==4;click=>{root.page(4);}move(d)=>{if d>0{browser.focus();root.page(2);}else{downloads.focus();root.page(1);}}}
                    browser:=NavItem {title:"Browser";icon:"\u{e774}";chosen:root.section==2;click=>{root.page(2);}move(d)=>{if d>0{following.focus();root.page(3);}else{media.focus();root.page(4);}}}
                    following:=NavItem {title:"Following";icon:"\u{e728}";chosen:root.section==3;click=>{root.page(3);}move(d)=>{if d>0{application.focus();root.page(0);}else{browser.focus();root.page(2);}}}
                    application:=NavItem {title:"Application";icon:"\u{e713}";chosen:root.section==0;click=>{root.page(0);}move(d)=>{if d>0{downloads.focus();root.page(1);}else{following.focus();root.page(3);}}}
                    Rectangle{vertical-stretch:1;}
                }
            }
            VerticalLayout {
                padding-left:20px;padding-right:15px;
                HorizontalLayout {height:66px;
                    Label {horizontal-stretch:1;font-size:20px;font-weight:600;text:["Application","Downloads","Browser","Following","Files & media"][root.section];}
                    SymbolButton{name:"Close settings";glyph:"\u{e711}";click=>{root.act("settings",0);}}
                }
                if root.section==1:ScrollView {
                    VerticalLayout {padding-right:7px;
                        HorizontalLayout {height:30px;Label{text:"Downloads at once";font-weight:600;}Rectangle{horizontal-stretch:1;}}
                        OptionStrip {name:"Downloads at once";options:["1","2","3","4","5","6","7","8"];current:root.parallel - 1;select(i)=>{root.parallel=i + 1;}}
                        Rectangle{height:12px;}
                        Label {height:30px;text:"Speed limit for each download (5M is 5 MB a second)";font-weight:600;}
                        HorizontalLayout {height:38px;spacing:10px;
                            OptionStrip {name:"Speed limit";options:["None","1M","2M","5M","10M","25M"];
                                current:root.rate=="" ? 0 : root.rate=="1M" ? 1 : root.rate=="2M" ? 2 : root.rate=="5M" ? 3 : root.rate=="10M" ? 4 : root.rate=="25M" ? 5 : -1;
                                select(i)=>{root.rate=["","1M","2M","5M","10M","25M"][i];}}
                            Field {width:106px;hint:"Custom";invalid:root.settings-error(root.rate,false,"")!="";value <=> root.rate;}
                        }
                        Rectangle{height:18px;}
                        Setting{title:"Video folder";value:root.dir;help:root.dir;Link{label:"Open";click=>{root.act("open-video",0);}}Link{label:"Browse…";accent:true;click=>{root.act("folder",0);}}}
                        Setting{title:"Audio folder";value:root.sound=="" ? "Same as videos" : root.sound;help:root.sound=="" ? root.dir : root.sound;
                            if root.sound!="":Link{leaves:true;label:"Reset";click=>{root.sound="";}}
                            Link{label:"Open";click=>{root.act("open-audio",0);}}Link{label:"Browse…";accent:true;click=>{root.act("folder",1);}}}
                        Rectangle{vertical-stretch:1;}
                    }
                }
                if root.section==4:ScrollView {
                    VerticalLayout {padding-right:7px;
                        Label{height:30px;text:"File names";font-weight:600;}
                        OptionStrip{name:"File names";options:["Title","Channel - Title","Date - Title"];current:root.names=="channel" ? 1 : root.names=="date" ? 2 : 0;select(i)=>{root.names=["title","channel","date"][i];}}
                        Muted{height:32px;text:(root.names=="channel" ? "Northline - " : root.names=="date" ? "2026-11-28 - " : "")+"The coast [abc123] [1080p].mp4";}
                        Label{height:32px;text:"MP3 bitrate";font-weight:600;}
                        OptionStrip{name:"MP3 bitrate";options:["Auto","320K","192K","128K"];current:root.bitrate=="0" ? 0 : root.bitrate=="320K" ? 1 : root.bitrate=="192K" ? 2 : 3;select(i)=>{root.bitrate=["0","320K","192K","128K"][i];}}
                        Rectangle{height:9px;}
                        SwitchRow{title:"Download subtitles";checked:root.subs;toggle=>{root.subs=!root.subs;}}
                        HorizontalLayout{height:40px;spacing:12px;Muted{text:" Language code";}Field{value <=> root.lang;hint:"en or pt-BR";invalid:root.settings-error("",root.subs,root.lang)!="";}}
                        SwitchRow{title:"Skip sponsor segments";checked:root.sponsors;toggle=>{root.sponsors=!root.sponsors;}}
                        Rectangle{vertical-stretch:1;}
                    }
                }
                if root.section==2:ScrollView {
                    VerticalLayout {padding-right:7px;
                        Label{height:30px;text:"Sign in with";font-weight:600;}
                        if root.browsers.length==0:Muted{height:36px;text:"No supported browsers found.";}
                        if root.browsers.length>0:HorizontalLayout{height:36px;alignment:LayoutAlignment.start;
                            for b in root.browsers:Link{label:b=="firefox" ? "Firefox" : b=="edge" ? "Edge" : b=="chrome" ? "Chrome" : "Brave";accent:b==root.browser-name;click=>{root.browser-name=b;}}}
                        SwitchRow{title:"Use a separate browser profile";checked:root.separate;toggle=>{root.separate=!root.separate;}}
 Setting{title:"Signed-in sites";value:root.connection;Link{label:"Sign in";accent:true;click=>{root.act("settings",0);if !root.settings{root.access=true;}}}}
 for item in root.sites:HorizontalLayout{height:36px;padding-top:3px;padding-bottom:3px;Muted{text:item.title;horizontal-stretch:1;}Link{leaves:true;label:"Stay signed out";click=>{root.act("block-site",item.id);}}Link{leaves:true;label:"Disconnect";click=>{root.act("disconnect-one",item.id);}}}
 if root.connected:Link{leaves:true;label:"Disconnect all";click=>{root.act("disconnect",0);}}
 if root.blocked.length>0:Muted{height:25px;text:"Always signed out";}
 for item in root.blocked:HorizontalLayout{height:34px;padding-top:2px;padding-bottom:2px;Muted{text:item.title;horizontal-stretch:1;overflow:elide;}Link{leaves:true;label:"Allow";click=>{root.act("allow-site",item.id);}}}
 Muted{height:48px;wrap:word-wrap;text:"The Grabber stops using your sign-ins when you close it. Separate profiles stay on your PC until you choose Forget profile.";}
 Setting{title:"Extension";value:"Chrome, Edge or Brave";Link{label:root.edit-setting=="guide" ? "Hide steps" : "Show steps";click=>{root.toggle-setting("guide");}}}
 if root.edit-setting=="guide":VerticalLayout{height:182px;
 HorizontalLayout{height:51px;Muted{wrap:word-wrap;text:"1. Choose Set up. It connects the extension to The Grabber and opens its folder.";horizontal-stretch:1;}VerticalLayout{padding-top:10px;Link{accent:true;label:"Set up";click=>{root.act("extension",0);}}}}
 HorizontalLayout{height:70px;Muted{wrap:word-wrap;text:"2. On your browser’s Extensions page, turn on Developer mode, choose Load unpacked and pick that folder.";horizontal-stretch:1;}VerticalLayout{padding-top:20px;Link{label:"Copy path";click=>{root.act("copy-extension",0);}}}}
 Muted{height:61px;wrap:word-wrap;text:"3. Open The Grabber’s extension and choose Check connection. If you already had it, reload it first.";}
 }
 Setting{title:"Bookmark";value:"Send a page to The Grabber";Link{label:"Set up";click=>{root.act("bookmark",0);}}}
 Rectangle{vertical-stretch:1;}
 }}

                if root.section==3:ScrollView {
                    VerticalLayout {padding-right:7px;
                        Label{height:30px;text:"Check for new videos" + (root.frequency==1 || root.frequency==6 || root.frequency==12 || root.frequency==24 ? "" : " every "+root.frequency+" hours");font-weight:600;}
                        OptionStrip{name:"Check frequency";options:["Hourly","6 hours","12 hours","Daily"];current:root.frequency==1 ? 0 : root.frequency==6 ? 1 : root.frequency==12 ? 2 : root.frequency==24 ? 3 : -1;select(i)=>{root.frequency=[1,6,12,24][i];}}
                        Muted{height:42px;text:"The Grabber checks while it’s open. If a check fails, it tries again in an hour.";wrap:word-wrap;}
 Setting{title:"Following";value:root.follows.length==0 ? "You’re not following any playlists" : root.follows.length==1 ? "1 playlist" : root.follows.length+" playlists";if root.follows.length>0:Link{label:root.checking-lists ? "Stop checking" : "Check all";click=>{root.act(root.checking-lists ? "cancel-checks" : "check-all",0);}}}
 if root.follows.length==0:Muted{text:"Paste a playlist link and choose Follow. New videos then download on their own.";height:65px;wrap:word-wrap;}
 for item in root.follows:HorizontalLayout{height:56px;VerticalLayout{horizontal-stretch:1;alignment:center;Label{height:21px;text:item.title;}Muted{height:20px;text:item.info;}}
 HorizontalLayout{padding-top:13px;Link{off:root.checking-lists;label:"Folder";click=>{root.act("follow-folder",item.id);}}Link{off:root.checking-lists;label:"Check";click=>{root.act("check",item.id);}}Link{leaves:true;label:"Unfollow";click=>{root.act("unfollow",item.id);}}}}
 Rectangle{vertical-stretch:1;}

                    }
                }
                if root.section==0:ScrollView {
                    VerticalLayout {padding-right:7px;
 Setting{title:"The Grabber";value:root.release+(root.installed ? "" : "  ·  Portable");help:"An installed copy checks for updates every day. A portable copy only updates its media tools.";
 if !root.updating:Link{leaves:!root.restart-ready;label:root.restart-ready ? "Restart now" : root.installed ? "Check for updates" : "Update tools";accent:true;click=>{root.act(root.restart-ready ? "restart" : "update",0);}}
 if root.updating:Muted{text:"Checking…";}}
 if root.release-status!="":Muted{height:31px;text:root.release-status;color:#ff996e;}
 Setting{title:"Import from 0.8";value:"Preferences and history";help:"Brings back your 0.8 preferences and adds your history. Your 0.8 files don’t change.";Link{label:"Import…";click=>{root.act("import",0);}}}
 Setting{title:"Help";value:"Setup and troubleshooting";Link{label:"Open guide";click=>{root.act("guide",0);}}}
 Setting{title:"Media tools";value:"yt-dlp, FFmpeg and Deno";
    Link{label:root.edit-setting=="advanced" ? "Hide versions" : "Show versions";click=>{root.toggle-setting("advanced");}}}
 if root.edit-setting=="advanced":VerticalLayout{
 Setting{title:"yt-dlp";value:root.engine-state;help:"Reads video pages and downloads media. Update installs a managed copy.";
 if !root.updating:Link{leaves:true;label:"Update";accent:true;click=>{root.act("engine-update",0);}}}
 Setting{title:"FFmpeg";value:root.ff-state;help:"Combines video and audio, converts formats and cuts clips.";}
 Setting{title:"Deno";value:root.deno-state;help:"Runs the scripts yt-dlp uses to read YouTube pages.";}
 }
 HorizontalLayout{height:44px;padding-top:7px;padding-bottom:7px;Muted{text:"The Grabber for Windows";horizontal-stretch:1;}Link{label:root.edit-setting=="about" ? "Hide credits" : "About";click=>{root.toggle-setting("about");}}}
 if root.edit-setting=="about":HorizontalLayout{height:112px;alignment:center;AboutSlint{}}
 Rectangle{vertical-stretch:1;}
 }}

                Rectangle {height:1px;background:#232323;}
                HorizontalLayout {height:50px;spacing:7px;
                    Muted{wrap:word-wrap;horizontal-stretch:1;color:root.warning!="" || root.msg!="" ? #ffad81 : #afafaf;
                        text:root.msg!="" ? root.msg : root.warning!="" ? root.warning+" If you close Settings now, the old value stays." : Hints.detail!="" ? Hints.detail : "Changes save when you close Settings.";}
                    SymbolButton{
                        // Slint drops the keyboard from a hidden button, so this one stays until the section list has it.
                        property<bool> idle:root.msg=="" && self.focused;
                        changed idle=>{if self.idle{root.nav-request+=1;}}
                        visible:root.msg!="" || self.focused;width:root.msg!="" ? 34px : 0px;name:"Dismiss";glyph:"\u{e711}";click=>{root.msg="";}}
                }
            }
        }
    }
 }
 // Keep the caption above the settings backdrop and outside the scrolling content.
 Rectangle{x:0px;y:0px;width:root.width;height:root.caption-height;background:#0f0f0f;
 if root.can-undo && !root.settings:Link{x:10px;y:1px;height:34px;label:"Undo";click=>{root.act("undo",0);}}
 if root.custom-caption:HorizontalLayout{x:parent.width - 138px;width:138px;height:parent.height;
 for cmd[i] in ["Minimize",root.maximized-frame ? "Restore" : "Maximize","Close"]:Rectangle{
 width:46px;background:button.has-hover ? (i==2 ? #c42b1c : button.pressed ? #393939 : #292929) : transparent;
 accessible-role:AccessibleRole.button;accessible-label:cmd;accessible-action-default=>{root.window-command(i);}
 Label{text:i==0 ? "\u{e921}" : i==1 ? (root.maximized-frame ? "\u{e923}" : "\u{e922}") : "\u{e8bb}";font-family:"Segoe MDL2 Assets";font-size:10px;horizontal-alignment:center;color:#f0f0f0;}
 button:=TouchArea{clicked=>{root.window-command(i);}}
 }}
 gear:=SymbolButton{x:parent.width - (root.custom-caption ? 178px : 43px);y:1px;height:34px;name:"Settings";glyph:"\u{e713}";loud:root.settings;hint-below:true;click=>{root.act("settings",0);}}
 FocusScope{enabled:root.settings;focus-on-click:false;x:0px;y:0px;width:1px;height:1px;focus-gained=>{root.nav-request+=1;}}
 }
 }
}
}
