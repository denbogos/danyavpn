$ErrorActionPreference='Stop'
$root=(Resolve-Path "$PSScriptRoot/../..").Path
$work=Join-Path ([IO.Path]::GetTempPath()) ('danya-failover-'+[Guid]::NewGuid().ToString('N'))
New-Item $work -ItemType Directory|Out-Null
$cases=@'
        FailoverPolicy p=new FailoverPolicy();
        check(!p.failed(1000));
        p.healthy();
        check(!p.failed(2000));
        check(p.failed(17000));
        p.restarted(17000);
        check(p.failures==0);
        check(!p.failed(18000));
        check(!p.failed(33000));
        check(p.failed(77000));
        p.networkChanged();
        check(!p.failed(80000));
        p.healthy();
        check(!p.failed(85000));
        check(p.failed(100000));
        p.restarted(100000);
        p.networkChanged();
        check(!p.failed(101000));
        check(!p.failed(102000));
        p.reset();
        check(p.failures==0 && p.nextChange==0);
        for(int i=1;i<=12;i++){
            long now=i*90000;
            check(!p.failed(now));
            check(p.failed(now+15000));
            p.restarted(now+15000);
        }
'@
Push-Location $work
try {
    Copy-Item "$root/android/DanyaVPN/src/cc/danya/vpn/FailoverPolicy.java" .
    Copy-Item "$root/windows/DanyaVPN.App/FailoverPolicy.cs" .
    @"
package cc.danya.vpn;
class PolicyTest {
    static int n;
    static void check(boolean pass){if(!pass)throw new AssertionError(n+1);n++;}
    public static void main(String[] args){
$cases
        System.out.println("Android OK "+n);
    }
}
"@|Set-Content PolicyTest.java -Encoding utf8NoBOM
    javac -proc:none -d . FailoverPolicy.java PolicyTest.java
    if($LASTEXITCODE){throw 'javac'}
    java -cp . cc.danya.vpn.PolicyTest
    if($LASTEXITCODE){throw 'Android'}
    '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net8.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><OutputType>Exe</OutputType></PropertyGroup></Project>'|Set-Content Test.csproj
    @"
using DanyaVPN;
int n=0;
void check(bool pass){if(!pass)throw new Exception((n+1).ToString());n++;}
$cases
Console.WriteLine("Windows OK "+n);
"@|Set-Content Program.cs -Encoding utf8NoBOM
    dotnet run --project Test.csproj -p:NuGetAudit=false
    if($LASTEXITCODE){throw 'Windows'}
} finally {Pop-Location}
