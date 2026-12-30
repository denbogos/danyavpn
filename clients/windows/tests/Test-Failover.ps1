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
        check(p.retried && !p.backup);
        check(!p.failed(18000));
        check(!p.failed(33000));
        check(p.failed(77000));
        p.switched(true,77000);
        check(!p.retried && p.backup);
        check(!p.sample(true,79000));
        check(!p.sample(true,137000));
        check(!p.sample(true,137001));
        check(!p.sample(false,197000));
        check(p.confirmations==0);
        check(!p.sample(true,257000));
        check(!p.sample(true,317000));
        p.networkChanged();
        check(!p.sample(true,377000));
        check(!p.sample(true,437000));
        check(p.sample(true,497000));
        p.switched(false,497000);
        check(!p.backup && !p.retried);
        check(!p.failed(498000));
        check(!p.failed(499000));
        check(!p.sample(true,600000));
        p.reset();
        check(!p.backup && !p.retried && p.failures==0 && p.confirmations==0);
        p.switched(true,100);
        for(int i=1;i<=3;i++){
            long now=i*90000+100;
            p.failed(now);
            check(p.sample(true,now)==(i==3));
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
