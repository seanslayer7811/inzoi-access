using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Speech.Synthesis;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

static class Data {
    public static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = 8000000, RecursionLimit = 150 };
    public static Dictionary<string, object> Map(object o) { return o as Dictionary<string, object> ?? new Dictionary<string, object>(); }
    public static object Get(object o, string key) { object v; return Map(o).TryGetValue(key, out v) ? v : null; }
    public static string Str(object o) { return o == null ? "" : o is string ? (string)o : o is IDictionary || o is IList ? Json.Serialize(o) : Convert.ToString(o); }
    public static string S(object o, string key) { return Str(Get(o, key)); }
    public static IEnumerable<object> Items(object o) { var a = o as IEnumerable; return a == null || o is string || o is IDictionary ? new object[0] : a.Cast<object>(); }
    public static object Parse(string s) { try { return Json.DeserializeObject(s); } catch { return s; } }
    public static Dictionary<string,object> D(params object[] p) { var d = new Dictionary<string,object>(); for(int i=0;i<p.Length;i+=2) d[(string)p[i]]=p[i+1]; return d; }
}

sealed class Mcp : IDisposable {
    readonly HttpClient http;
    readonly string endpoint;
    string session, protocol = "2025-03-26";
    int next;
    Dictionary<string,object> tools;
    public Mcp(string endpoint = "http://127.0.0.1:11212/mcp") {
        this.endpoint=endpoint;
        http=new HttpClient(new HttpClientHandler { UseProxy=false, AllowAutoRedirect=false });
        http.Timeout=TimeSpan.FromSeconds(8);
    }
    public void Reset() { session=null; tools=null; }
    public void Dispose() { http.Dispose(); }
    public static object MatchResponse(string raw, int id) {
        var obj=Data.Parse(raw);
        if(Data.S(obj,"id")!=id.ToString()) return null;
        if(Data.Get(obj,"error")!=null) throw new Exception("Game interface: "+Data.S(Data.Get(obj,"error"),"message"));
        return Data.Get(obj,"result");
    }
    async Task<object> Rpc(string method, object args, bool notification=false) {
        int id=++next;
        var payload=Data.D("jsonrpc","2.0","method",method,"params",args);
        if(!notification) payload["id"]=id;
        using(var req=new HttpRequestMessage(HttpMethod.Post,endpoint)) {
            req.Content=new StringContent(Data.Json.Serialize(payload),Encoding.UTF8,"application/json");
            req.Headers.TryAddWithoutValidation("Accept","application/json, text/event-stream");
            if(session!=null) req.Headers.TryAddWithoutValidation("Mcp-Session-Id",session);
            req.Headers.TryAddWithoutValidation("MCP-Protocol-Version",protocol);
            using(var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(8)))
            using(var res=await http.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,deadline.Token)) {
                if((int)res.StatusCode==404) Reset();
                res.EnsureSuccessStatusCode();
                IEnumerable<string> values;
                if(res.Headers.TryGetValues("Mcp-Session-Id",out values)) session=values.FirstOrDefault();
                if(notification) return null;
                using(var stream=await res.Content.ReadAsStreamAsync())
                using(deadline.Token.Register(()=>stream.Dispose()))
                using(var reader=new StreamReader(stream)) {
                    if(res.Content.Headers.ContentType!=null && res.Content.Headers.ContentType.MediaType=="text/event-stream") {
                        var data=new StringBuilder(); string line;
                        while((line=await reader.ReadLineAsync())!=null) {
                            if(line.StartsWith("data:")) data.AppendLine(line.Substring(5).TrimStart());
                            else if(line.Length==0 && data.Length>0) {
                                var match=MatchResponse(data.ToString(),id); data.Clear();
                                if(match!=null) return match;
                            }
                        }
                        if(data.Length>0) { var match=MatchResponse(data.ToString(),id); if(match!=null)return match; }
                    } else {
                        var match=MatchResponse(await reader.ReadToEndAsync(),id); if(match!=null)return match;
                    }
                }
            }
        }
        throw new Exception("Game interface returned no matching response.");
    }
    async Task Connect() {
        if(tools!=null)return;
        var init=await Rpc("initialize",Data.D("protocolVersion",protocol,"capabilities",Data.D(),"clientInfo",Data.D("name","inZOI Access","version","0.1.0")));
        string negotiated=Data.S(init,"protocolVersion"); if(negotiated!="")protocol=negotiated;
        await Rpc("notifications/initialized",Data.D(),true);
        var found=new Dictionary<string,object>(); string cursor="";
        for(int page=0;page<100;page++) {
            var list=await Rpc("tools/list",cursor=="" ? Data.D() : Data.D("cursor",cursor));
            foreach(var tool in Data.Items(Data.Get(list,"tools")))found[Data.S(tool,"name")]=tool;
            cursor=Data.S(list,"nextCursor"); if(cursor=="")break;
            if(page==99)throw new Exception("Game tool list did not finish.");
        }
        tools=found;
    }
    public async Task<object> Call(string command, Dictionary<string,object> args) {
        await Connect();
        string name=command.Replace('.','_');
        if(!tools.ContainsKey(name)) {
            if(tools.ContainsKey(command))name=command;
            else throw new Exception("This game build does not expose "+command+". Menu access requires this command; no action was sent.");
        }
        var properties=Data.Map(Data.Get(Data.Get(tools[name],"inputSchema"),"properties"));
        foreach(string key in args.Keys)if(!properties.ContainsKey(key))throw new Exception("This build does not support parameter "+key+" for "+command+".");
        var result=await Rpc("tools/call",Data.D("name",name,"arguments",args));
        if(Data.S(result,"isError").Equals("true",StringComparison.OrdinalIgnoreCase))throw new Exception("Game rejected the request: "+ContentText(result));
        object value=Data.Get(result,"structuredContent");
        if(value==null) {
            var texts=Data.Items(Data.Get(result,"content")).Where(x=>Data.S(x,"type")=="text").Select(x=>Data.Parse(Data.S(x,"text"))).ToArray();
            value=texts.Length==1?texts[0]:texts;
        }
        if(Data.S(value,"success").Equals("false",StringComparison.OrdinalIgnoreCase) || Data.Get(value,"error")!=null)
            throw new Exception("Game rejected the request: "+Data.Str(value));
        return value;
    }
    static string ContentText(object value) { return string.Join(" ",Data.Items(Data.Get(value,"content")).Select(x=>Data.S(x,"text"))); }
}

sealed class MenuItemData {
    public string Ref, Label, Role, State, ScrollRef;
    public bool Disabled;
    public override string ToString() { return Label+(Role==""?"":", "+Role)+(State==""?"":", "+State); }
}
static class MenuParser {
    public static List<MenuItemData> Read(object root) { var list=new List<MenuItemData>(); Walk(root,list,"",0); return list; }
    static string First(object o, params string[] keys) { foreach(var k in keys) { var v=Data.Get(o,k); if(v is string && ((string)v).Trim()!="")return ((string)v).Trim(); } return ""; }
    static void Walk(object o,List<MenuItemData> list,string scroll,int depth) {
        if(depth>100)return;
        var map=o as Dictionary<string,object>;
        if(map==null) { foreach(var child in Data.Items(o))Walk(child,list,scroll,depth+1); return; }
        string role=First(o,"role","type"), reference=Data.S(o,"ref");
        if(reference!="" && (role.ToLowerInvariant().Contains("scroll") || role.ToLowerInvariant().Contains("list") || map.ContainsKey("offset")))scroll=reference;
        string label=First(o,"label","text","accessible_name","title","name");
        string state=Data.S(o,"state");
        if(Data.Get(o,"value")!=null)state+=(state==""?"":", ")+"value "+Data.Str(Data.Get(o,"value"));
        if(map.ContainsKey("checked"))state+=(state==""?"":", ")+(Data.S(o,"checked").ToLowerInvariant()=="true"?"checked":"not checked");
        bool disabled=Data.S(o,"enabled").ToLowerInvariant()=="false" || state.ToLowerInvariant().Contains("disabled") || state.ToLowerInvariant().Contains("unreachable");
        if(reference!="" || label!="") {
            if(label=="")label="Unlabelled "+(role==""?"control":role)+" "+reference.Split('/').Last();
            if(reference=="" || !list.Any(x=>x.Ref==reference))list.Add(new MenuItemData {Ref=reference,Label=label,Role=role,State=state,Disabled=disabled,ScrollRef=scroll});
        }
        foreach(var kv in map)if(kv.Value is IDictionary || kv.Value is IList) {
            if(new[]{"rect","state","value","style","bounds","position"}.Contains(kv.Key))continue;
            Walk(kv.Value,list,scroll,depth+1);
        }
        if(Data.S(o,"truncated").ToLowerInvariant()=="true")list.Add(new MenuItemData {Ref="",Label="Menu is truncated. Scroll to reach additional controls.",Role="notice",State=""});
        if(role=="more")list.Add(new MenuItemData {Ref="",Label=Data.S(o,"count")+" additional items. Scroll to reveal them.",Role="notice",State=""});
    }
    public static MenuItemData Revalidate(MenuItemData old,List<MenuItemData> fresh) {
        return fresh.FirstOrDefault(x=>x.Ref!="" && x.Ref==old.Ref && x.Label==old.Label && x.Role==old.Role && !x.Disabled);
    }
}

sealed class AccessForm : Form {
    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hwnd,int id,uint modifiers,uint key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hwnd,int id);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint pid);
    [DllImport("nvdaControllerClient.dll",CharSet=CharSet.Unicode)] static extern int nvdaController_speakText(string text);
    [DllImport("nvdaControllerClient.dll")] static extern int nvdaController_cancelSpeech();
    [DllImport("nvdaControllerClient.dll")] static extern int nvdaController_testIfRunning();
    readonly Mcp client=new Mcp();
    readonly ListBox menu=new ListBox();
    readonly Label status=new Label();
    readonly System.Windows.Forms.Timer timer=new System.Windows.Forms.Timer();
    readonly SpeechSynthesizer fallback=new SpeechSynthesizer();
    readonly string logDir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"inZOI Access");
    List<MenuItemData> nodes=new List<MenuItemData>();
    bool busy, keys, changing, background, announced;
    int index=-1;
    public AccessForm(bool background) {
        this.background=background; Text="inZOI Access 0.1 — menu reader"; Width=800; Height=550;
        Directory.CreateDirectory(logDir);
        var panel=new FlowLayoutPanel {Dock=DockStyle.Top,Height=65};
        var refresh=new Button {Text="&Refresh menu",AutoSize=true}; refresh.Click+=async(s,e)=>await Run(RefreshMenu);
        var activate=new Button {Text="&Activate selected",AutoSize=true}; activate.Click+=async(s,e)=>await Run(ActivateItem);
        var help=new Button {Text="&Help",AutoSize=true}; help.Click+=(s,e)=>MessageBox.Show(this,HelpText,"inZOI Access help");
        panel.Controls.AddRange(new Control[]{refresh,activate,help});
        status.Dock=DockStyle.Bottom;status.Height=60;status.Text="Open inZOI yourself. Press Ctrl+Alt+M in the game to read its menu.";
        menu.Dock=DockStyle.Fill;menu.AccessibleName="Game menu controls";
        menu.SelectedIndexChanged+=(s,e)=>{if(!changing && menu.SelectedIndex>=0){index=menu.SelectedIndex;SaySelection();}};
        menu.KeyDown+=async(s,e)=>{if(e.KeyCode==Keys.Enter){e.Handled=true;e.SuppressKeyPress=true;await Run(ActivateItem);}else if(e.KeyCode==Keys.F5){e.Handled=true;await Run(RefreshMenu);}};
        Controls.Add(menu);Controls.Add(panel);Controls.Add(status);
        timer.Interval=500; timer.Tick+=(s,e)=>WatchFocus();
        Shown+=(s,e)=>{timer.Start();if(background)Hide();};
        FormClosed+=(s,e)=>{timer.Stop();SetKeys(false);client.Dispose();fallback.Dispose();};
    }
    public const string HelpText="Start inZOI Access, then launch inZOI yourself.\r\n\r\nIn the game:\r\nCtrl+Alt+M: read or refresh visible menu\r\nCtrl+Alt+Down / Up: next or previous item\r\nCtrl+Alt+Enter: activate selected item\r\nCtrl+Alt+R: repeat selected item\r\nCtrl+Alt+Page Down / Page Up: scroll selected list\r\nCtrl+Alt+H: speak shortcut help\r\n\r\nThese shortcuts only register while inZOI is in front. Normal Tab and arrow keys are unchanged. The companion window also has an accessible list and buttons.\r\n\r\nReads the game's local modding interface at port 11212. If the game interface is unavailable or lacks menu commands, an error is spoken. No game is launched automatically. Text entry and arbitrary sliders are not implemented in this first version. Unlabelled controls are identified as unlabelled.\r\n\r\nA local last-menu.json and access.log are stored in LocalAppData/inZOI Access for troubleshooting. Nothing is uploaded.";
    bool GameForeground() {
        uint pid;GetWindowThreadProcessId(GetForegroundWindow(),out pid);
        try { using(var p=Process.GetProcessById((int)pid))return p.ProcessName.Equals("inZOI-Win64-Shipping",StringComparison.OrdinalIgnoreCase) || p.ProcessName.Equals("inZOI",StringComparison.OrdinalIgnoreCase); } catch{return false;}
    }
    void WatchFocus() {
        bool game=GameForeground();SetKeys(game);
        if(game && !announced){announced=true;Say("inZOI Access ready. Press Control Alt M to read the menu.");}
    }
    void SetKeys(bool on) {
        if(keys==on)return;
        uint[] hotkeys={(uint)Keys.M,(uint)Keys.Down,(uint)Keys.Up,(uint)Keys.Enter,(uint)Keys.R,(uint)Keys.PageDown,(uint)Keys.PageUp,(uint)Keys.H};
        for(int i=0;i<hotkeys.Length;i++) {
            if(on){if(!RegisterHotKey(Handle,100+i,0x4003,hotkeys[i]))Log("Hotkey unavailable: "+hotkeys[i]);}
            else UnregisterHotKey(Handle,100+i);
        }
        keys=on;
    }
    protected override void WndProc(ref Message m) {
        if(m.Msg==0x0312) {
            int id=m.WParam.ToInt32()-100;
            if(!GameForeground())return;
            // Awaiting is delegated: WndProc itself must return synchronously.
            Dispatch(id);return;
        }
        base.WndProc(ref m);
    }
    async void Dispatch(int id) {
        if(id==0)await Run(RefreshMenu);
        else if(id==1 || id==2){if(busy){Say("Updating menu. Please wait.");return;}MoveSelection(id==1?1:-1);}
        else if(id==3)await Run(ActivateItem);
        else if(id==4)SaySelection();
        else if(id==5 || id==6)await Run(()=>ScrollMenu(id==5?1:-1));
        else if(id==7)Say("Control Alt M reads menus. Control Alt Up and Down select. Control Alt Enter activates. Control Alt R repeats. Control Alt Page Up and Page Down scroll.");
    }
    async Task Run(Func<Task> action) {
        if(busy){Say("Updating menu. Please wait.");return;}
        busy=true;
        try {await action();}
        catch(Exception ex){client.Reset();nodes.Clear();index=-1;menu.Items.Clear();Log(ex.ToString());Say("Menu access failed. "+(ex is HttpRequestException || ex is TaskCanceledException ? "Cannot reach the inZOI game interface on port 11212. Wait for the main menu, then press Control Alt M again." : ex.Message));}
        finally{busy=false;}
    }
    async Task<List<MenuItemData>> Fetch() {
        var raw=await client.Call("ui.get_tree",Data.D("max_nodes",1000));
        File.WriteAllText(Path.Combine(logDir,"last-menu.json"),Data.Json.Serialize(raw),Encoding.UTF8);
        return MenuParser.Read(raw);
    }
    void Fill(List<MenuItemData> fresh,MenuItemData previous) {
        nodes=fresh; index=previous==null?-1:nodes.FindIndex(x=>x.Ref==previous.Ref && x.Label==previous.Label);
        if(index<0 && nodes.Count>0)index=0;
        changing=true;menu.BeginUpdate();menu.Items.Clear();foreach(var n in nodes)menu.Items.Add(n);menu.SelectedIndex=index;menu.EndUpdate();changing=false;
    }
    MenuItemData Selected {get{return index>=0 && index<nodes.Count?nodes[index]:null;}}
    async Task RefreshMenu() {var old=Selected;Fill(await Fetch(),old);if(nodes.Count==0)Say("No menu controls were returned. Wait for the menu to finish loading and try again.");else Say("Menu refreshed. "+SelectionText());}
    void MoveSelection(int direction) {
        if(nodes.Count==0){Say("Press Control Alt M to read the menu first.");return;}
        index=(index+direction+nodes.Count)%nodes.Count;changing=true;menu.SelectedIndex=index;changing=false;SaySelection();
    }
    string SelectionText(){return Selected==null?"No item selected. Press Control Alt M to read the menu.":Selected.ToString()+". "+(index+1)+" of "+nodes.Count;}
    void SaySelection(){Say(SelectionText());}
    async Task ActivateItem() {
        var selected=Selected;
        if(selected==null || selected.Ref==""){Say("This is readable text, not an activatable control.");return;}
        if(selected.Disabled){Say("This control is unavailable.");return;}
        var fresh=await Fetch();var verified=MenuParser.Revalidate(selected,fresh);
        Fill(fresh,selected);
        if(verified==null){Say("The menu changed. Select the item again.");return;}
        await client.Call("ui.click",Data.D("ref",verified.Ref,"force",false));
        await Task.Delay(350);Fill(await Fetch(),null);Say("Activation sent. "+SelectionText());
    }
    async Task ScrollMenu(int direction) {
        var selected=Selected;
        if(selected==null || string.IsNullOrEmpty(selected.ScrollRef)){Say("Select an item inside a scrollable list first.");return;}
        var fresh=await Fetch();var verified=MenuParser.Revalidate(selected,fresh);Fill(fresh,selected);
        if(verified==null || verified.ScrollRef!=selected.ScrollRef){Say("The menu changed. Select the item again.");return;}
        var container=fresh.FirstOrDefault(x=>x.Ref==verified.ScrollRef);
        int distance=container!=null && container.Role.ToLowerInvariant().Contains("list")?3:350;
        await client.Call("ui.scroll",Data.D("ref",verified.ScrollRef,"delta",direction*distance,"wheel",false));
        await Task.Delay(250);Fill(await Fetch(),null);Say("List scrolled. "+SelectionText());
    }
    void Say(string text) {
        if(IsDisposed)return;status.Text=text;
        try{if(nvdaController_testIfRunning()==0){nvdaController_cancelSpeech();if(nvdaController_speakText(text)==0)return;}}catch(Exception ex){Log("NVDA: "+ex.Message);}
        try{fallback.SpeakAsyncCancelAll();fallback.SpeakAsync(text);}catch(Exception ex){Log("Speech: "+ex.Message);}
    }
    void Log(string line){try{var path=Path.Combine(logDir,"access.log");if(File.Exists(path)&&new FileInfo(path).Length>1000000)File.WriteAllText(path,"");File.AppendAllText(path,DateTime.Now.ToString("s")+" "+line+Environment.NewLine);}catch{}}
}

static class Program {
    [STAThread] static void Main(string[] args) {
        bool created;using(var mutex=new Mutex(true,"Local\\inZOIAccessCompanion",out created)) {
            if(!created){MessageBox.Show("inZOI Access is already running. In the game, press Ctrl+Alt+M.");return;}
            Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new AccessForm(args.Contains("--background")));
        }
    }
}
