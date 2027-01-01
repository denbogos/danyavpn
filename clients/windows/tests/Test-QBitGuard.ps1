#Requires -Version 7
#Requires -RunAsAdministrator
# Only the disposable test binary receives filters. No changes to the running VPN.
$ErrorActionPreference='Stop'
$root=Join-Path ([IO.Path]::GetTempPath()) ('danya-net-'+[guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($root)
$guard=Get-Content "$PSScriptRoot/../DanyaVPN.App/DnsLeakGuard.cs" -Raw
$guard=$guard.Remove($guard.IndexOf('// 1. Блокировка'),$guard.IndexOf('engine.AddQBitPolicy')-$guard.IndexOf('// 1. Блокировка'))
$guard=$guard.Remove($guard.IndexOf('DenyClientName(sublayer, "qbittorrent.exe"'),$guard.IndexOf('if (!File.Exists(path))')-$guard.IndexOf('DenyClientName(sublayer, "qbittorrent.exe"'))
$guard=$guard.Replace('if (!File.Exists(path)) continue;', 'DenyClientName(sublayer, "danyatestqbit.exe"); if (Environment.GetEnvironmentVariable("DANYA_PORTABLE") == "1") return; { var path = Environment.ProcessPath!;')
$guard=$guard.Replace('if (!direct || !trustedLocation) continue;', 'if (!direct || !trustedLocation) return;')
if($guard.Contains('engine.AddKillSwitchV4') -or $guard.Contains('"qbittorrent.exe"') -or !$guard.Contains('var path = Environment.ProcessPath!;')){throw 'isolation failed'}
Set-Content "$root\DnsLeakGuard.cs" $guard
$vpn=Get-Content "$PSScriptRoot/../DanyaVPN.App/VpnService.cs" -Raw
$job=$vpn.Substring($vpn.IndexOf('internal static Microsoft.Win32.SafeHandles.SafeFileHandle OwnCore'),$vpn.IndexOf('    DnsLeakGuard? _dnsGuard;')-$vpn.IndexOf('internal static Microsoft.Win32.SafeHandles.SafeFileHandle OwnCore'))
Set-Content "$root\Job.cs" ("using System.Diagnostics; using System.Runtime.InteropServices; static class Job { "+$job+" }")
Set-Content "$root\Probe.csproj" '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net8.0-windows</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><AssemblyName>DanyaTestQbit</AssemblyName><OutputType>Exe</OutputType></PropertyGroup></Project>'
Set-Content "$root\Program.cs" @'
using DanyaVPN;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
if(args.Length>0 && args[0]=="child"){Thread.Sleep(20000);return;}
if(args.Length>0 && args[0]=="owner"){
 using var child=Process.Start(Environment.ProcessPath!,"child")!;
 using var job=Job.OwnCore(child);
 Console.WriteLine(child.Id);
 Console.Out.Flush();
 Thread.Sleep(20000);return;
}
using(var host=Process.Start(new ProcessStartInfo(Environment.ProcessPath!,"owner"){RedirectStandardOutput=true,UseShellExecute=false})!){
 using var child=Process.GetProcessById(int.Parse(host.StandardOutput.ReadLine()!));
 if(child.HasExited)throw new Exception("child failed");
 host.Kill();host.WaitForExit();
 if(!child.WaitForExit(3000))throw new Exception("orphan core");
 Console.WriteLine("Owner exit terminates child: PASS");
}
int ix(NetworkInterface n)=>n.GetIPProperties().GetIPv4Properties()!.Index;
var nic=NetworkInterface.GetAllNetworkInterfaces().First(n=>n.OperationalStatus==OperationalStatus.Up && (n.NetworkInterfaceType==NetworkInterfaceType.Ethernet || n.NetworkInterfaceType==NetworkInterfaceType.Wireless80211) && n.GetIPProperties().GatewayAddresses.Any() && n.Name!="DanyaVPN");
var tun=NetworkInterface.GetAllNetworkInterfaces().Single(n=>n.Name=="DanyaVPN");
if(!Environment.ProcessPath!.EndsWith("DanyaTestQbit.exe",StringComparison.OrdinalIgnoreCase))throw new Exception("Test exe only");

bool Check(IPAddress ip, bool tcp=false){
 using var receiver=new Socket(ip.AddressFamily,tcp?SocketType.Stream:SocketType.Dgram,tcp?ProtocolType.Tcp:ProtocolType.Udp);
 receiver.Bind(new IPEndPoint(ip,0)); if(tcp)receiver.Listen(1);
 using var s=new Socket(ip.AddressFamily,tcp?SocketType.Stream:SocketType.Dgram,tcp?ProtocolType.Tcp:ProtocolType.Udp);
 try{
 if(tcp){var task=s.ConnectAsync(receiver.LocalEndPoint!);try{task.Wait(400);}catch(AggregateException){return false;}}
 else s.SendTo(new byte[]{1},receiver.LocalEndPoint!);
 return receiver.Poll(300000,SelectMode.SelectRead);
 }catch(SocketException ex){Console.WriteLine(ex.SocketErrorCode);return false;}
}
var eth=nic.GetIPProperties().UnicastAddresses.First(g=>g.Address.AddressFamily==AddressFamily.InterNetwork).Address;
var vpn=tun.GetIPProperties().UnicastAddresses.First(g=>g.Address.AddressFamily==AddressFamily.InterNetwork).Address;

void Run(string stage,bool ethernet,bool tunnel){
 var got=(Check(eth),Check(eth,true),Check(vpn),Check(vpn,true),Check(IPAddress.IPv6Loopback));
 if(got!=(ethernet,ethernet,tunnel,tunnel,tunnel))throw new Exception(stage+": "+got);
 Console.WriteLine(stage+" PASS "+got);
}
Run("baseline",true,true);
foreach(bool portable in new[]{false,true}) {
 Environment.SetEnvironmentVariable("DANYA_PORTABLE",portable?"1":"0");
 using var server=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp);
 server.Bind(new IPEndPoint(vpn,0));
 using var stream=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp);
 bool delivered(){
    try{stream.SendTo(new byte[]{1},server.LocalEndPoint!);}
    catch(SocketException e) when(e.SocketErrorCode==SocketError.AccessDenied){return false;}
    if(!server.Poll(300000,SelectMode.SelectRead))return false;
    server.Receive(new byte[8]);return true;
 }
 if(!delivered())throw new Exception("baseline UDP");
 DnsLeakGuard? old=null;
 try{
 foreach(var x in new[]{(0,true),(ix(tun),true),(ix(nic),true),(ix(tun),false),(0,true)}) {
    var current=DnsLeakGuard.Start(x.Item1,false,false,null,x.Item2);
    old?.Dispose();old=current;
    if(current.QBitAllowed!=(!portable&&x.Item2&&x.Item1!=ix(nic)) || current.QBitInstalled==portable)
        throw new Exception("Displayed rule state disagrees with expected policy");
    if(delivered())throw new Exception("existing UDP flow delivered");
    Run($"portable={portable} idx={x.Item1} direct={x.Item2}",!portable&&x.Item2&&x.Item1!=ix(nic),false);
 }
 }finally{old?.Dispose();}
 Run("released",true,true);
}
'@
dotnet build "$root\Probe.csproj" -c Release --nologo
if($LASTEXITCODE){throw 'build failed'}
& "$root\bin\Release\net8.0-windows\DanyaTestQbit.exe"
if($LASTEXITCODE){throw 'network policy failed'}
