using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;

static class Tests {
    static int count;
    static void Check(bool pass,string name) { if(!pass)throw new Exception("FAIL: "+name);count++;Console.WriteLine("PASS: "+name); }
    static void Main() { Run().GetAwaiter().GetResult(); Console.WriteLine(count+" checks passed. No game launched or contacted."); }
    static async Task Run() {
        var tree=Data.Parse("{\"windows\":[{\"name\":\"Options\",\"children\":[{\"ref\":\"window/list\",\"role\":\"list\",\"children\":[{\"ref\":\"window/play\",\"role\":\"button\",\"label\":\"Play\"},{\"role\":\"text\",\"text\":\"Welcome\"},{\"ref\":\"window/delete\",\"role\":\"button\",\"label\":\"Delete\",\"state\":[\"disabled\"]}]}]}],\"truncated\":true}");
        var nodes=MenuParser.Read(tree);
        var play=nodes.Single(n=>n.Label=="Play");
        Check(play.ScrollRef=="window/list","scroll parent tracked");
        Check(nodes.Single(n=>n.Label=="Welcome").Ref=="","read-only text is not clickable");
        Check(nodes.Single(n=>n.Label=="Delete").Disabled,"disabled controls recognized");
        Check(nodes.Any(n=>n.Label.Contains("truncated")),"truncated tree announced");
        Check(MenuParser.Revalidate(play,nodes)!=null,"unchanged selection accepted");
        var recycled=MenuParser.Read(Data.Parse("{\"ref\":\"window/play\",\"role\":\"button\",\"label\":\"Delete save\"}"));
        Check(MenuParser.Revalidate(play,recycled)==null,"recycled reference with changed label rejected");
        Check(MenuParser.Revalidate(nodes.Single(n=>n.Label=="Delete"),nodes)==null,"disabled activation rejected");
        Check(Mcp.MatchResponse("{\"jsonrpc\":\"2.0\",\"id\":99,\"result\":{}}",1)==null,"unrelated response ignored");
        bool rpcError=false;try{Mcp.MatchResponse("{\"id\":1,\"error\":{\"message\":\"test error\"}}",1);}catch{rpcError=true;}
        Check(rpcError,"RPC errors surfaced");

        var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();
        int port=((IPEndPoint)listener.LocalEndpoint).Port;
        var server=Task.Run(async()=> {
            for(int step=0;step<5;step++)using(var socket=await listener.AcceptTcpClientAsync())using(var stream=socket.GetStream()) {
                var header=new StringBuilder();int last=0;
                while(true){int b=stream.ReadByte();if(b<0)throw new Exception("Unexpected disconnect");header.Append((char)b);last=header.Length;if(last>=4 && header.ToString(last-4,4)=="\r\n\r\n")break;}
                var lines=header.ToString().Split(new[]{"\r\n"},StringSplitOptions.None);
                int length=int.Parse(lines.First(x=>x.StartsWith("Content-Length:",StringComparison.OrdinalIgnoreCase)).Split(':')[1]);
                byte[] body=new byte[length];int pos=0;while(pos<length)pos+=await stream.ReadAsync(body,pos,length-pos);
                var request=Data.Parse(Encoding.UTF8.GetString(body));string method=Data.S(request,"method");
                if(step>0)Check(header.ToString().Contains("Mcp-Session-Id: test-session"),"session retained on request "+step);
                string response="", mime="application/json";int status=200;
                if(step==0){Check(method=="initialize","MCP initialization first");response=Data.Json.Serialize(Data.D("id",Data.Get(request,"id"),"result",Data.D("protocolVersion","2025-03-26","capabilities",Data.D())));}
                else if(step==1){Check(method=="notifications/initialized","initialization notification");status=202;}
                else if(step==2){Check(method=="tools/list","tool discovery");response=Data.Json.Serialize(Data.D("id",Data.Get(request,"id"),"result",Data.D("tools",new[]{Data.D("name","ui_get_tree","inputSchema",Data.D("properties",Data.D("max_nodes",Data.D("type","integer"))))})));}
                else {
                    Check(method=="tools/call","tool invocation");
                    Check(Data.S(Data.Get(request,"params"),"name")=="ui_get_tree","canonical tool mapping");
                    if(step==3){mime="text/event-stream";response="event: message\ndata: {\"jsonrpc\":\"2.0\",\"method\":\"notifications/progress\"}\n\ndata: "+Data.Json.Serialize(Data.D("id",Data.Get(request,"id"),"result",Data.D("content",new[]{Data.D("type","text","text","{\"ref\":\"main/start\",\"label\":\"Start\",\"role\":\"button\"}")})))+"\n\n";}
                    else response=Data.Json.Serialize(Data.D("id",Data.Get(request,"id"),"result",Data.D("isError",true,"content",new[]{Data.D("type","text","text","test game refusal")})));
                }
                byte[] bytes=Encoding.UTF8.GetBytes(response);
                string heads="HTTP/1.1 "+status+" OK\r\nContent-Type: "+mime+"\r\nContent-Length: "+bytes.Length+"\r\nConnection: close\r\n"+(step==0?"Mcp-Session-Id: test-session\r\n":"")+"\r\n";
                byte[] headBytes=Encoding.ASCII.GetBytes(heads);await stream.WriteAsync(headBytes,0,headBytes.Length);await stream.WriteAsync(bytes,0,bytes.Length);
            }
        });
        try {using(var client=new Mcp("http://127.0.0.1:"+port+"/mcp")) {
            var result=await client.Call("ui.get_tree",Data.D("max_nodes",1000));
            Check(MenuParser.Read(result).Single().Label=="Start","SSE response parsed after notification");
            bool rejected=false;try{await client.Call("ui.get_tree",Data.D("max_nodes",1000));}catch(Exception e){rejected=e.Message.Contains("test game refusal");}
            Check(rejected,"game refusal propagated without retry");
            bool missing=false;try{await client.Call("ui.click",Data.D("ref","main/start"));}catch(Exception e){missing=e.Message.Contains("does not expose");}
            Check(missing,"missing command rejected without sending action");
            bool badParam=false;try{await client.Call("ui.get_tree",Data.D("unknown",true));}catch(Exception e){badParam=e.Message.Contains("parameter");}
            Check(badParam,"unsupported parameters rejected locally");
        }
        await server;}finally{listener.Stop();}
    }
}
