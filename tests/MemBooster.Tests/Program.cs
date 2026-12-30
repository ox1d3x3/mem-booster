// Logic tests with no test framework: run with "dotnet run --project tests/MemBooster.Tests".
// Everything is written to a temporary folder, so your own profile and settings are safe.
using MemBooster;
using MemBooster.Models;
using MemBooster.Services;

int n=0,f=0; void Ok(bool c,string m){n++; if(!c){f++;Console.WriteLine("FAIL "+m);}}
// plan
var svc=new AppServiceTarget("PIA","Private Internet Access","pia-service.exe");
var plan=BoostEngine.CreatePlan(new[]{"a.exe","A.EXE","shell.exe","pia-service.exe"},new[]{svc},new[]{"SHELL.exe","pia-service.exe","other.exe"});
Ok(plan.CloseExeNames.SequenceEqual(new[]{"a.exe"}),"close dedup"); Ok(plan.TrimExeNames.SequenceEqual(new[]{"shell.exe"}),"trim"); Ok(!plan.TrimExeNames.Contains("pia-service.exe"),"service never trimmed"); Ok(plan.AllExeNames.Count()==3,"all");
// diff
var r=new Random(1); var pool=Enumerable.Range(0,60).Select(i=>new object()).ToArray();
for(int k=0;k<5000;k++){var cur=pool.OrderBy(_=>r.Next()).Take(r.Next(60)).ToList(); var want=pool.OrderBy(_=>r.Next()).Take(r.Next(60)).ToList(); ListDiff.Apply(cur,want); if(!cur.SequenceEqual(want)){Ok(false,"diff");break;}} Ok(true,"diff");
// profiles
var dir=Path.Combine(Path.GetTempPath(),"mem-booster-tests-"+Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir); var ps=new ProfileService(dir);
ps.SaveLocalProfile(new[]{"chrome.exe","Discord.exe"},new[]{"SysMain","cbdhsvc_","Audiosrv","vgc"},true,true); var p=ps.LoadLocalProfile();
Ok(p.ExecutableNames.Count()==2&&p.AutoStopServices&&p.HighPerformancePower,"roundtrip"); Ok(p.ServiceNames.OrderBy(x=>x).SequenceEqual(new[]{"cbdhsvc_","SysMain"}.OrderBy(x=>x)),"only catalog services survive");
ps.SaveLocalProfile(new[]{"chrome.exe"},null,false,true); Ok(ps.LoadLocalProfile().HighPerformancePower,"power w/o services");
File.WriteAllText(ps.LocalProfilePath,"<MemBoosterProfile version=\"0.7.0\" name=\"x\"><Processes><Process executable=\"brave.exe\"/><Process executable=\"smartscreen.exe\"/><Process executable=\"lsass.exe\"/></Processes><Services autoStop=\"true\"><Service name=\"WSearch\"/><Service name=\"WinDefend\"/></Services></MemBoosterProfile>");
p=ps.LoadLocalProfile(); Ok(p.ExecutableNames.SequenceEqual(new[]{"brave.exe"}),"protected apps refused"); Ok(p.AutoStopServices&&!p.HighPerformancePower&&p.ServiceNames.SequenceEqual(new[]{"WSearch"}),"v0.7 profile");
File.WriteAllText(ps.LocalProfilePath,"<MemBoosterProfile version=\"0.6.20\" name=\"x\"><Processes><Process executable=\"brave.exe\"/></Processes></MemBoosterProfile>"); p=ps.LoadLocalProfile(); Ok(p.ExecutableNames.Count()==1&&p.ServiceNames.Count==0&&!p.AutoStopServices,"v0.6 profile");
var saved=File.ReadAllText(ps.LocalProfilePath); ps.SaveHandover(new ProfileData("h",new[]{"steam.exe"})); Ok(ps.TakeHandover()!.ExecutableNames.Count()==1,"handover"); Ok(ps.TakeHandover() is null,"handover once"); Ok(File.ReadAllText(ps.LocalProfilePath)==saved,"handover leaves saved profile alone");
// settings
File.WriteAllText(ps.SettingsPath,"<MemBoosterSettings version=\"0.7.0\" theme=\"Light\"/>"); var s=ps.LoadSettings(); Ok(s.Theme=="Light"&&s.SmartClose&&!s.FastBoost&&s.ConfirmBoost&&!s.BoostWarningAccepted,"old settings defaults");
ps.SaveSettings(s with{SmartClose=false,FastBoost=true,ConfirmBoost=false,BoostWarningAccepted=true,LatestReleaseVersion="0.9"}); ps.SaveThemePreference("Dark"); s=ps.LoadSettings(); Ok(s.Theme=="Dark"&&!s.SmartClose&&s.FastBoost&&!s.ConfirmBoost&&s.BoostWarningAccepted&&s.LatestReleaseVersion=="0.9","settings roundtrip");
// catalog
foreach(var x in new[]{"SysMain","cbdhsvc_1a2b3","GoogleUpdaterService147.0.1","wuauserv"}) Ok(ServiceControlService.TryMatchCatalog(x,out _),x);
foreach(var x in new[]{"Audiosrv","vgc","vgk","BEService","EasyAntiCheat_EOS","WinDefend","bthserv","XblAuthManager","GamingServices","Dnscache","Steam Client Service","","UnknownSvc"}) Ok(!ServiceControlService.TryMatchCatalog(x,out _),"never: "+x);
foreach(var x in new[]{"WSAIFabricSvc","InventorySvc","MSSQL$SQLEXPRESS","postgresql-x64-16","MySQL80","UnistoreSvc_4f2a1"}) Ok(ServiceControlService.TryMatchCatalog(x,out _),x);
foreach(var x in new[]{"MDCoreSvc","webthreatdefsvc","TrustedInstaller","WbioSrvc","mpssvc","NVDisplay.ContainerLocalSystem"}) Ok(!ServiceControlService.TryMatchCatalog(x,out _),"never: "+x);
// app lists
foreach(var x in new[]{"TrustedInstaller.exe","TiWorker.exe","msiexec.exe","LogonUI.exe","vmmemWSL.exe"}) Ok(SafetyRules.IsBlocked(x),"protected: "+x);
foreach(var x in new[]{"GunWall.exe","steam.exe","vgc.exe","tailscaled.exe"}) Ok(!SafetyRules.IsAggressiveRecommendedForGamingBoost(x),"never auto-ticked: "+x);
foreach(var x in new[]{"PowerToys.ShortcutGuide.exe","wallpaper64.exe","ollama app.exe","WhatsApp.Root.exe"}) Ok(SafetyRules.IsExtremeRecommendedForGamingBoost(x),"extreme: "+x);
Ok(!SafetyRules.IsRecommendedForGamingBoost("bitwarden.exe"),"password manager not in Safe");
// what closing an app takes with it: brave > {renderer, crash handler, steam > {game, steamwebhelper}}, plus a reused parent PID
NativeProcessEntry P(int id,int parent,string exe,long t)=>new(id,parent,exe,0,0,t);
var procs=new[]{P(10,1,"brave.exe",100),P(11,10,"renderer.exe",110),P(12,10,"crashpad_handler.exe",110),P(13,10,"steam.exe",120),P(14,13,"mygame.exe",130),P(15,13,"steamwebhelper.exe",130),P(16,10,"older.exe",50),P(17,10,"svchost.exe",140)};
HashSet<string> T(params string[] x)=>new(x,StringComparer.OrdinalIgnoreCase);
var sel=ProcessService.SelectProcessTrees(procs,T("brave.exe")); Ok(sel.ProcessIds.SetEquals(new[]{10,11,12}),"tree keeps launcher and its game"); Ok(sel.Kept.Select(k=>k.ProcessId).Order().SequenceEqual(new[]{13,17}),"kept list");
sel=ProcessService.SelectProcessTrees(procs,T("brave.exe","steam.exe")); Ok(sel.ProcessIds.SetEquals(new[]{10,11,12,13,14,15}),"ticked launcher closes with its helpers");
sel=ProcessService.SelectProcessTrees(new[]{P(20,1,"explorer.exe",1),P(21,20,"notepad.exe",2),P(22,20,"mygame.exe",3)},T("explorer.exe","notepad.exe")); Ok(sel.ProcessIds.SetEquals(new[]{20,21}),"explorer closes alone");
// Game Ready rules
IReadOnlyList<GameReadyCheck> E(GameReadyFacts f,int services=0)=>GameReadyRules.Evaluate(f,services);
GameReadyLevel? L(IEnumerable<GameReadyCheck> c,string title)=>c.FirstOrDefault(x=>x.Title.StartsWith(title))?.Level;
var clean=E(new GameReadyFacts{Displays=[new(2560,1440,240,240)]}); Ok(clean.All(c=>c.Level==GameReadyLevel.Good&&c.ActionText is null),"clean PC has nothing to fix"); Ok(L(clean,"Charger") is null&&L(clean,"GPU scheduling") is null&&L(clean,"Memory speed") is null,"unknown facts aren't judged");
Ok(L(E(new(){Displays=[new(1920,1080,60,144)]}),"Refresh")==GameReadyLevel.Improve,"60 of 144 Hz"); Ok(L(E(new(){Displays=[new(1920,1080,59,60)]}),"Refresh")==GameReadyLevel.Good,"59 is 60"); Ok(E(new(){Displays=[new(1,1,60,60),new(2,2,60,240)]}).Count(c=>c.Title.StartsWith("Refresh"))==2,"every screen");
var bad1=E(new(){OnBattery=true,PowerSaver=true,GameModeOff=true,BackgroundRecording=true,WindowedOptimisations=false,PointerPrecision=true,MemoryIntegrity=true,GpuScheduling=false,SystemDrive=new(5L<<30,500L<<30),GraphicsCards=["Intel","NVIDIA"],GameName="Game"},3);
Ok(bad1.Count(c=>c.Level==GameReadyLevel.Improve)==7&&bad1.Count(c=>c.Level==GameReadyLevel.Optional)==4,"worst case"); Ok(bad1.Select(c=>c.Level).SequenceEqual(bad1.Select(c=>c.Level).Order()),"worst first");
Ok(bad1.All(c=>c.Why.Length>0)&&bad1.Where(c=>c.Action==GameReadyAction.OpenUri).All(c=>Uri.TryCreate(c.Target,UriKind.Absolute,out _)),"every finding explained");
var options=new DeviceOptimizationService(dir).GetAvailableOptions().Select(o=>o.Id).ToHashSet(); Ok(bad1.Where(c=>c.Action is GameReadyAction.ApplyOption or GameReadyAction.ApplyAdminOption).All(c=>options.Contains(c.Target!)&&c.ActionText is not null),"fixes exist");
Ok(bad1.Single(c=>c.Title=="Memory integrity").Action==GameReadyAction.OpenUri,"never changes security");
MemoryModule M(MemoryKind k,int rated,int now,MemoryForm f=MemoryForm.Dimm)=>new(k,f,rated,now);
Ok(L(E(new(){MemoryModules=[M(MemoryKind.Ddr5,6000,4800),M(MemoryKind.Ddr5,6000,4800)]}),"Memory speed")==GameReadyLevel.Improve,"XMP off"); Ok(L(E(new(){MemoryModules=[M(MemoryKind.Ddr5,6000,6000),M(MemoryKind.Ddr5,6000,6000)]}),"Memory speed")==GameReadyLevel.Good,"EXPO on"); Ok(L(E(new(){MemoryModules=[M(MemoryKind.Ddr4,2666,2666),M(MemoryKind.Ddr4,2666,2666)]}),"Memory speed")==GameReadyLevel.Optional,"default speed"); Ok(L(E(new(){MemoryModules=[M(MemoryKind.Ddr5,4800,4800,MemoryForm.SoDimm)]}),"Memory speed")==GameReadyLevel.Good,"laptops have no XMP"); Ok(L(E(new(){MemoryModules=[M(MemoryKind.Ddr5,6000,6000)]}),"Memory sticks")==GameReadyLevel.Optional,"one stick");
// raw SMBIOS: header, a BIOS record with strings, a fitted DDR5 stick, an empty slot, end
byte[] Stick(int size){var r=new byte[0x28]; r[0]=17; r[1]=0x28; r[0x0C]=(byte)size; r[0x0D]=(byte)(size>>8); r[0x0E]=9; r[0x12]=0x22; BitConverter.GetBytes((ushort)6000).CopyTo(r,0x15); BitConverter.GetBytes((ushort)4800).CopyTo(r,0x20); return r;}
byte[] smbios=[..new byte[8],0,4,0,0,65,66,0,67,0,0,..Stick(16384),68,0,0,..Stick(0),0,0,127,4,0,0,0,0];
var sticks=GameReadyProbe.ParseMemoryModules(smbios); Ok(sticks.Count==1&&sticks[0]==new MemoryModule(MemoryKind.Ddr5,MemoryForm.Dimm,6000,4800),"smbios"); for(var cut=0;cut<smbios.Length;cut++) GameReadyProbe.ParseMemoryModules(smbios.AsSpan(0,cut)); Ok(true,"cut-off smbios is safe");
Ok(GameReadyProbe.MergeSetting("VRROptimizeEnable=1;SwapEffectUpgradeEnable=0;","SwapEffectUpgradeEnable","1")=="VRROptimizeEnable=1;SwapEffectUpgradeEnable=1;","merge keeps other settings"); Ok(GameReadyProbe.MergeSetting(null,"A","1")=="A=1;"&&GameReadyProbe.HasSetting("B=2; a=1 ;","A","1")&&!GameReadyProbe.HasSetting(null,"A","1"),"setting strings");
Ok(System.Runtime.InteropServices.Marshal.SizeOf<GameReadyProbe.DEVMODE>()==220,"DEVMODE size");
// state files keep their old format
File.WriteAllText(dir+"/stopped-services.json","[\"SysMain\",\"bad/name\"]"); Ok(new ServiceControlService(dir).HasStoppedServices(),"stopped state");
File.WriteAllText(dir+"/respawners.json","[\"HWiNFO64.exe\"]"); var rt=new RespawnTracker(dir); Ok(rt.IsRespawner("hwinfo64.exe"),"legacy respawn"); Ok(File.ReadAllText(dir+"/respawners.json").StartsWith("{"),"respawn migrated"); Ok(new RespawnTracker(dir).IsRespawner("hwinfo64.exe"),"respawn reload");
// power
var now=DateTime.UtcNow; Ok(PowerPlanService.StartedBeforeBoot(new("x",now.AddHours(-3).ToString("O")),now.AddHours(-1)),"restarted"); Ok(!PowerPlanService.StartedBeforeBoot(new("x",now.ToString("O")),now.AddHours(-1)),"same boot"); Ok(!PowerPlanService.StartedBeforeBoot(new("x","junk"),now),"junk date");
// Linux only: on Windows these would touch the real power plan and sign-in entry.
if(!OperatingSystem.IsWindows()){
var pw=new PowerPlanService(dir); Ok(!pw.IsActive,"power idle"); Ok(pw.Activate() is not null&&!pw.IsActive,"power fails safe when it can't read the plan"); File.WriteAllText(dir+"/power-session.json","{broken"); pw.RestoreIfRestarted(); Ok(pw.Restore() is null&&!pw.IsActive,"broken power state cleaned");
}
// engine with nothing to do, model
var log=new LoggerService(dir); var o=await new BoostEngine(new ProcessService(),new ServiceControlService(dir),log).RunAsync(new BoostPlan([],[],[]),TerminationOptions.Default); await o.LogsWritten; Ok(o.ClosedExeNames.Count==0&&File.Exists(log.BoostLogPath),"empty boost");
var g=new ProcessGroup("a.exe"); var ch=new List<string>(); g.PropertyChanged+=(_,e)=>ch.Add(e.PropertyName!); g.UpdateFrom(new("a.exe","A","P",5L<<30,3,true,"Safe","d"),true); Ok(g.CheckOpacity==1&&g.MemoryText=="5.0 GB"&&ch.Contains("SelectionOpacity")&&ch.Contains("FileText")&&g.FileText=="a.exe, 3 running","row"); g.UpdateFrom(new("a.exe","A","P",1,1,false,"Protected","d"),true); Ok(!g.IsSelected&&g.RowOpacity==0.5&&g.CheckOpacity==0,"protected row"); g.IsSelected=true; Ok(!g.IsSelected,"protected can't be ticked");
Ok(QuickBoost.IsRequested(["--BOOST"])&&!QuickBoost.IsRequested(["--resume"]),"args"); Ok(UpdateService.IsNewer("99.0",AppInfo.Version)&&!UpdateService.IsNewer(AppInfo.Version,AppInfo.Version)&&!UpdateService.IsNewer("0.7.0",AppInfo.Version),"version");
// game launcher
var game=Path.Combine(dir,"My Game, Deluxe & Co.url"); File.WriteAllText(game,""); File.WriteAllText(dir+"/evil.bat","");
Ok(GameLauncher.IsUsable(game),"game shortcut"); Ok(GameLauncher.DisplayName(game)=="My Game, Deluxe & Co","game name");
foreach(var bad in new[]{null,"","game.exe",dir+"/evil.bat",dir+"/gone.exe","steam://run/1"}) Ok(!GameLauncher.IsUsable(bad)&&GameLauncher.Launch(bad) is not null,"refused game: "+bad);
ps.SaveSettings(ps.LoadSettings() with{GamePath=game}); ps.SaveThemePreference("Light"); Ok(ps.LoadSettings().GamePath==game,"game kept"); ps.SaveProfile(dir+"/export.xml",new ProfileData("x",new[]{"a.exe"})); Ok(!File.ReadAllText(dir+"/export.xml").Contains("Deluxe"),"game never exported");
ps.SaveSettings(ps.LoadSettings() with{GamePath=null}); Ok(ps.LoadSettings().GamePath is null,"game forgotten");
// accent colours: readable everywhere they're used (WCAG AA, 4.5:1)
double Lum(uint c){double F(uint v){var x=(v&255)/255d; return x<=0.03928?x/12.92:Math.Pow((x+0.055)/1.055,2.4);} return 0.2126*F(c>>16)+0.7152*F(c>>8)+0.0722*F(c);}
double Contrast(uint a1,uint b1){var (x,y)=(Lum(a1),Lum(b1)); return (Math.Max(x,y)+0.05)/(Math.Min(x,y)+0.05);}
foreach(var c in AccentColor.All) Ok(new[]{c.Fill,c.FillHover,c.FillPressed}.All(f=>Contrast(f,0xFFFFFF)>=4.5)&&Contrast(c.OnDark,0x1C1C1F)>=4.5&&Contrast(c.OnLight,0xFFFFFF)>=4.5&&Contrast(c.OnLight,0xF4F4F6)>=4.5,"readable: "+c.Id);
Ok(AccentColor.Find(null).Id=="Blue"&&AccentColor.Find("violet").Id=="Violet"&&AccentColor.Find("nope").Id=="Blue","accent fallback"); Ok(AccentColor.All[1].Brushes(true).Select(b=>b.Key).Distinct().Count()==AccentColor.All[1].Brushes(false).Count(),"each brush painted once");
// new settings, and old files without them
File.WriteAllText(ps.SettingsPath,"<MemBoosterSettings theme='Dark' smartClose='false'/>"); var olds=ps.LoadSettings(); Ok(olds is {Accent:"Blue",AlwaysAdmin:false,LastGameId:null,SmartClose:false},"old settings still load");
ps.SaveSettings(olds with{Accent="Violet",AlwaysAdmin=true,LastGameId=""}); ps.SaveThemePreference("Light"); Ok(ps.LoadSettings() is {Accent:"Violet",AlwaysAdmin:true,LastGameId:"",Theme:"Light"},"new settings kept"); File.WriteAllText(ps.SettingsPath,"<MemBoosterSettings accent='x' alwaysAdmin='maybe'/>"); Ok(ps.LoadSettings() is {Accent:"Blue",AlwaysAdmin:false},"bad settings ignored");
// "leave services alone and don't ask" survives saving
ps.SaveProfile(dir+"/never.xml",new ProfileData("n",["a.exe"]){AutoStopServices=true}); Ok(ps.LoadProfile(dir+"/never.xml") is {AutoStopServices:true,ServiceNames.Count:0},"never ask kept"); Ok(ServiceControlService.TryMatchCatalog("AUEPLauncher",out _),"AMD telemetry listed");
// store links: only the stores' own format may ever be started
foreach(var x in new[]{"steam://rungameid/359550","uplay://launch/635/0","com.epicgames.launcher://apps/fn%3A4fe75bbc5a674f4f9b356b5c90567da5%3AFortnite?action=launch&silent=true"}) Ok(GameLauncher.IsAllowed(x)&&GameLauncher.IsUsable(x),"store link: "+x);
foreach(var x in new[]{"steam://run/1","steam://rungameid/1\" calc.exe","steam://rungameid/1\n","steam://rungameid/","http://evil/a.exe","uplay://launch/1/0/x","com.epicgames.launcher://apps/a\"b?action=launch&silent=true","file:///c:/a.exe","\\\\server\\a.bat"}) Ok(!GameLauncher.IsAllowed(x),"refused link: "+x);
// launchers' own lists
Ok(GameFinder.ParseSteamLibraries("\"libraryfolders\"{\"0\"{\"path\"\t\t\"C:\\\\Steam\" \"label\" \"\"} \"1\"{\"path\" \"D:\\\\Games\\\\Steam\"}}").SequenceEqual([@"C:\Steam",@"D:\Games\Steam"]),"steam libraries");
string Acf(string id,string name,int state)=>$"\"AppState\"\n{{\n\t\"appid\"\t\t\"{id}\"\n\t\"name\"\t\t\"{name}\"\n\t\"StateFlags\"\t\t\"{state}\"\n\t\"UserConfig\"\n\t{{\n\t\t\"name\"\t\t\"other\"\n\t}}\n}}";
Ok(GameFinder.ParseSteamManifest(Acf("359550","Tom Clancy's Rainbow Six\u00AE Siege",4))==new GameEntry("steam-359550","Tom Clancy's Rainbow Six Siege","steam://rungameid/359550","Steam"),"steam game");
Ok(GameFinder.ParseSteamManifest(Acf("228980","Steamworks Common Redistributables",4)) is null&&GameFinder.ParseSteamManifest(Acf("5","Half Done",1026)) is null&&GameFinder.ParseSteamManifest(Acf("x","Bad",4)) is null&&GameFinder.ParseSteamManifest("") is null,"steam skips");
var epic=GameFinder.ParseEpicManifest("{\"AppName\":\"Fortnite\",\"DisplayName\":\"Fortnite\",\"CatalogNamespace\":\"fn\",\"CatalogItemId\":\"4fe7\",\"MainGameAppName\":\"Fortnite\",\"bIsIncompleteInstall\":false,\"AppCategories\":[\"public\",\"games\"]}");
Ok(epic?.Target=="com.epicgames.launcher://apps/fn%3A4fe7%3AFortnite?action=launch&silent=true"&&epic.Id=="epic-fortnite"&&GameLauncher.IsAllowed(epic.Target),"epic game");
Ok(GameFinder.ParseEpicManifest("{\"AppName\":\"Dlc\",\"DisplayName\":\"Add-on\",\"MainGameAppName\":\"Main\"}") is null&&GameFinder.ParseEpicManifest("{\"AppName\":\"UE\",\"DisplayName\":\"Engine\",\"AppCategories\":[\"engines\"]}") is null&&GameFinder.ParseEpicManifest("nonsense") is null&&GameFinder.ParseEpicManifest("{\"AppName\":5}") is null,"epic skips");
// game library
foreach(var x in new[]{null,"","..\\x","a/b","A","a b",new string('a',81)}) Ok(!GameLibrary.IsValidId(x),"bad id: "+x); Ok(GameLibrary.IsValidId(epic!.Id)&&GameLibrary.IsValidId("gog-"+GameLibrary.ToIdPart("../1 2")),"ids are safe");
var lib=new GameLibrary(ps); var siege=GameFinder.ParseSteamManifest(Acf("359550","Siege",4))!; var mine=GameLibrary.FromFile(game);
Ok(lib.LoadSaved().Count==0&&lib.Find("x") is null&&!lib.HasProfile(siege.Id)&&lib.LoadProfile(siege.Id) is null,"empty library"); Ok(mine.IsAddedByHand&&mine.Id==GameLibrary.FromFile(game.ToUpperInvariant()).Id&&GameLibrary.IsValidId(mine.Id),"stable id");
lib.SaveProfile(siege,new ProfileData("x",["brave.exe","svchost.exe"]){ServiceNames=["SysMain","EvilService"],HighPerformancePower=true}); lib.Remember(mine); lib.Remember(mine);
var own=lib.LoadProfile(siege.Id)!; Ok(own.Name=="Siege"&&own.ExecutableNames.SequenceEqual(["brave.exe"])&&own.ServiceNames.SequenceEqual(["SysMain"])&&own.HighPerformancePower,"own profile keeps the safety rules"); Ok(!File.ReadAllText(dir+"/games/"+siege.Id+".xml").Contains("steam://"),"profile never says what to start");
Ok(lib.LoadSaved().Count==2&&lib.Find(siege.Id)==siege,"remembered"); Ok(lib.Merge([siege]).Select(x=>x.Id).SequenceEqual([siege.Id,mine.Id])&&lib.Merge([]).Single()==mine,"uninstalled game hidden, profile kept"); Ok(lib.HasProfile(siege.Id),"still there");
lib.Forget(mine.Id); lib.DeleteProfile(siege.Id); lib.DeleteProfile(siege.Id); Ok(lib.LoadSaved().Single()==siege&&!lib.HasProfile(siege.Id),"forget");
File.WriteAllText(dir+"/games.xml","<G><Game id='../a' name='n' target='steam://rungameid/1' source='s'/><Game id='b' name='n' target='c:\\evil.bat' source='s'/><Game id='c' name='n' target='steam://rungameid/2' source='s'/></G>"); Ok(lib.LoadSaved().Single().Id=="c","tampered list"); File.WriteAllText(dir+"/games.xml","<broken"); Ok(lib.LoadSaved().Count==0,"damaged list");
ps.SaveSettings(ps.LoadSettings() with{GamePath=siege.Target,GameTitle="Siege"}); Ok(ps.LoadSettings() is {GameTitle:"Siege"} st&&st.GamePath==siege.Target,"game title kept");
Ok(QuickBoost.GetGameId(["--boost"]) is null&&QuickBoost.GetGameId(["--boost","--game","steam-1"])=="steam-1"&&QuickBoost.GetGameId(["--game"])=="","game argument"); Ok(QuickBoost.ShortcutName(null)=="Mem-Booster Boost"&&QuickBoost.ShortcutName("Tom Clancy's: Rainbow/Six\u2122  Siege")=="Boost Tom Clancy's RainbowSix Siege"&&QuickBoost.ShortcutName("\u539F\u795E")=="Boost game","shortcut name");
// hog finder: 10 s on 8 processors. brave has 2 processes, one restarted under a reused PID.
NativeProcessEntry A(int id,string exe,long start,double cpu,long mb=0)=>new(id,1,exe,0,0,start){CpuTime=(long)(cpu*TimeSpan.TicksPerSecond),IoBytes=mb<<20};
NativeProcessEntry[] b4=[A(0,"",0,500),A(1,"brave.exe",1,100),A(2,"brave.exe",1,900),A(3,"idle.exe",1,50),A(4,"copy.exe",1,0),A(5,"render.exe",1,0)], af=[A(0,"",0,580),A(1,"brave.exe",1,104),A(2,"brave.exe",9,4),A(3,"idle.exe",1,50),A(4,"copy.exe",1,0,500),A(5,"render.exe",1,0),A(6,"new.exe",9,0.8)];
var hogs=HogFinder.Compare(b4,af,[new(5,"0_3D",30),new(5,"0_Copy",20),new(1,"0_3D",3),new(2,"0_3D",4),new(99,"0_3D",90)],10,8);
AppActivity H(string x)=>hogs.Single(a=>a.ExeName==x); Ok(Math.Abs(H("brave.exe").CpuPercent-10)<1e-6&&H("brave.exe").GpuPercent==7,"adds up an app's processes"); Ok(H("render.exe").GpuPercent==30,"busiest engine, not the sum"); Ok(H("copy.exe").MegabytesPerSecond==50&&Math.Abs(H("new.exe").CpuPercent-1)<1e-6,"data and new processes"); Ok(hogs.Count==4&&hogs.Select(h=>h.Score).SequenceEqual(hogs.Select(h=>h.Score).OrderDescending()),"idle left out, busiest first");
Ok(H("brave.exe").Text.Contains("CPU")&&H("copy.exe").Text=="50 MB/s"&&new AppActivity("a",0.1,0,0).Text=="","activity text"); Ok(HogFinder.Compare(b4,af,[],0,8).Count==0&&HogFinder.Compare([],[],[],1,1).Count==0,"no division by zero");
Ok(HogFinder.TryParseGpuInstance("pid_1234_luid_0x0_0xC1A2_phys_0_eng_0_engtype_3D",out var gp,out var ge)&&gp==1234&&ge=="luid_0x0_0xC1A2_phys_0_eng_0_engtype_3D","gpu instance"); foreach(var x in new[]{null,"","pid_","pid_x_y","pid_5","luid_1"}) Ok(!HogFinder.TryParseGpuInstance(x,out _,out _),"bad gpu instance: "+x);
try{Directory.Delete(dir,true);}catch{}
Console.WriteLine($"{n-f}/{n} passed"); return f==0?0:1;
