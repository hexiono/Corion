using Corion.Shell;

var tests = new (string, Action)[] {
    ("clock design imports are declarative bounded and portable", () => {
        var clock=new ClockCustomizationOptions{Style="wall",Size=260,AccentColor="#FFCC00",FaceAsset=new string('a',64)+".gif"};
        var copy=ClockDesignStore.Parse(ClockDesignStore.Export(clock));Check(copy.Style=="wall"&&copy.Size==260&&copy.FaceAsset=="");
        foreach(var bad in new[]{"{}","{\"schemaVersion\":2,\"clock\":{}}","{\"schemaVersion\":1,\"clock\":{\"html\":\"<script>bad</script>\"}}","{\"schemaVersion\":1,\"clock\":null}",new string('x',17000)})
            Reject(()=>ClockDesignStore.Parse(bad));
    }),
    ("3.20 custom clocks and independent element styles survive serialization", () => {
        var clock=typeof(ModsCustomizationOptions).GetProperty("Clock");Check(clock is not null);
        var elements=typeof(ModsCustomizationOptions).GetProperty("Elements");Check(elements is not null);
        var json=new System.Text.Json.JsonSerializerOptions{PropertyNamingPolicy=System.Text.Json.JsonNamingPolicy.CamelCase};
        var value=System.Text.Json.JsonSerializer.Deserialize<ModsCustomizationOptions>("{\"clock\":{\"style\":\"watch\",\"size\":240},\"elements\":[{\"id\":\"wordmark\",\"color\":\"#D4C0A3\",\"fontSize\":48,\"opacity\":0.8}]}",json)!;
        ModsCustomizationOptions.Validate(value);
        var copy=System.Text.Json.JsonSerializer.Serialize(value,json);Check(copy.Contains("watch")&&copy.Contains("#D4C0A3"));
        foreach(var bad in new[]{"{\"clock\":{\"style\":\"html\"}}","{\"clock\":{\"size\":20}}","{\"clock\":{\"faceAsset\":\"https://bad.test/face.gif\"}}","{\"elements\":[{\"id\":\"address\"}]}","{\"elements\":[{\"id\":\"wordmark\",\"opacity\":2}]}","{\"elements\":[{\"id\":\"search\",\"fontSize\":2}]}"})
            Reject(()=>ModsCustomizationOptions.Validate(System.Text.Json.JsonSerializer.Deserialize<ModsCustomizationOptions>(bad,json)!));
        var positions=new ModsCustomizationOptions{Positions=[new("wordmark",.3,.4),new("date",.5,.6),new("search",.2,.6)]};ModsCustomizationOptions.Validate(positions);
        Check(positions.ForExistingShortcuts([]).Positions.Length==3);
    }),
    ("3.1 surface and version controls serialize and retain defaults", () => {
        foreach(var name in new[]{"FramelessShortcuts","SolidSearchBar","ShowVersionInToolbar"}){
            var property=typeof(ModsCustomizationOptions).GetProperty(name);Check(property is not null);
            var options=new ModsCustomizationOptions();Check(!(bool)property!.GetValue(options)!);
            property.SetValue(options,true);
            var copy=System.Text.Json.JsonSerializer.Deserialize<ModsCustomizationOptions>(System.Text.Json.JsonSerializer.Serialize(options))!;
            Check((bool)property.GetValue(copy)!);
        }
    }),
    ("moving a legacy sidebar folder home overrides its pin without changing membership", () => {
        var property=typeof(ModsCustomizationOptions).GetProperty("HomepageFolderIds");Check(property is not null);
        var options=new ModsCustomizationOptions();property!.SetValue(options,new[]{"research"});
        var method=typeof(ModsCustomizationOptions).GetMethod("FolderInSidebar");Check(method is not null);
        Check(!(bool)method!.Invoke(options,new object[]{"research",true})!);
        Check((bool)method.Invoke(options,new object[]{"other",true})!);
        Check(((string[])property.GetValue(options.ForExistingShortcuts(new[]{"other"}))!).Length==0);
        Reject(()=>ModsCustomizationOptions.Validate(options with {SidebarFolderIds=["research"]}));
        property.SetValue(options,Enumerable.Repeat("research",13).ToArray());Reject(()=>ModsCustomizationOptions.Validate(options));
    }),
    ("ordinary folder pins replace editor overrides and preserve other folders", () => {
        var home=new ModsCustomizationOptions{HomepageFolderIds=["research"],SidebarFolderIds=["school"]};
        var pinned=home.WithFolderSidebarPin("research",true);ModsCustomizationOptions.Validate(pinned);
        Check(pinned.FolderInSidebar("research")&&pinned.FolderInSidebar("school")&&!pinned.HomepageFolderIds.Contains("research"));
        var returned=pinned.WithFolderSidebarPin("research",false);ModsCustomizationOptions.Validate(returned);
        Check(!returned.FolderInSidebar("research",true)&&returned.FolderInSidebar("school"));
        Check(home.HomepageFolderIds.SequenceEqual(new[]{"research"}));
    }),
    ("sidebar folder placement is a bounded saved Mods property", () => {
        var property=typeof(ModsCustomizationOptions).GetProperty("SidebarFolderIds");
        Check(property is not null);
        var json=new System.Text.Json.JsonSerializerOptions{PropertyNamingPolicy=System.Text.Json.JsonNamingPolicy.CamelCase};
        var options=System.Text.Json.JsonSerializer.Deserialize<ModsCustomizationOptions>("{\"sidebarFolderIds\":[\"research\"]}",json)!;
        Check(((string[])property!.GetValue(options)!).SequenceEqual(new[]{"research"}));
        Check(((string[])property.GetValue(options.ForExistingShortcuts(new[]{"other"}))!).Length==0);
        property.SetValue(options,Enumerable.Repeat("research",13).ToArray());Reject(()=>ModsCustomizationOptions.Validate(options));
    }),
    ("sizes reject nonfinite, duplicate and out-of-range dimensions", () => {
        var json = new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy=System.Text.Json.JsonNamingPolicy.CamelCase };
        foreach(var sizes in new[]{"[{\"id\":\"first\",\"width\":47,\"height\":72}]","[{\"id\":\"first\",\"width\":72,\"height\":241}]","[{\"id\":\"first\",\"width\":72,\"height\":72},{\"id\":\"first\",\"width\":80,\"height\":80}]","[{\"id\":\"logo\",\"width\":321,\"height\":321}]","[{\"id\":\"clock\",\"width\":200,\"height\":100,\"fontSize\":161}]"})
            Reject(()=>ModsCustomizationOptions.Validate(System.Text.Json.JsonSerializer.Deserialize<ModsCustomizationOptions>("{\"sizes\":"+sizes+"}",json)!));
        Reject(()=>ModsCustomizationOptions.Validate(new(){Sizes=[new("first",double.NaN,72)]}));
        Reject(()=>ModsCustomizationOptions.Validate(new(){Sizes=[new("clock",200,100,FontSize:double.PositiveInfinity)]}));
        Reject(()=>ModsCustomizationOptions.Validate(new(){Sizes=Enumerable.Range(0,65).Select(i=>new CanvasSize("link-"+i,72,72)).ToArray()}));
    }),
    ("resize preserves all four opposite anchors and clamps finite bounds", () => {
        var original=new CanvasRect(100,80,100,60);var bounds=new CanvasSizeBounds(48,48,360,240);
        foreach(var corner in new[]{"nw","ne","sw","se"}){
            var next=HomepageCanvasLayout.Resize(original,corner,corner.Contains('w')?-40:40,corner.Contains('n')?-24:24,bounds,800,600,true);
            Check(Math.Abs(next.Width/next.Height-100d/60)<.00001);
            Check((corner.Contains('w')?next.X+next.Width:next.X)==(corner.Contains('w')?200:100));
            Check((corner.Contains('n')?next.Y+next.Height:next.Y)==(corner.Contains('n')?140:80));
        }
        var clamped=HomepageCanvasLayout.Resize(new(10,20,90,90),"se",1000,1000,bounds,200,150,false);
        Check(clamped==new CanvasRect(10,20,190,130));
    }),
    ("small viewport fitting retains intended dimensions and saved sizes reconcile with folders", () => {
        Check(HomepageCanvasLayout.FitSize(320,240,180,120,true)==(160d,120d));
        var configuration=new ModsCustomizationOptions{Sizes=[new("clock",300,100,FontSize:80),new("logo",130,130),new("folder",80,60),new("deleted",72,72)]};
        var retained=configuration.ForExistingShortcuts(["folder"]);Check(retained.Sizes.Length==3&&configuration.Sizes.Length==4);
        ModsCustomizationOptions.Validate(new(){Positions=Enumerable.Range(0,64).Select(i=>new CanvasPlacement("item-"+i,0,0)).ToArray()});
    }),
    ("size changes survive Save, roll back on Cancel and stay editable after failed writes", () => {
        var edit=new ModsEditSession<ModsCustomizationOptions>(new(){Positions=[new("first",.2,.3)],Sizes=[new("first",72,72)]},1,2);
        edit.Update(edit.Draft with{Sizes=[new("first",120,80,false)]});Check(edit.IsDirty&&edit.Draft.Positions[0].X==.2);
        edit.Discard();Check(edit.Draft.Sizes[0].Width==72&&!edit.IsDirty);
        edit.Update(edit.Draft with{Sizes=[new("first",120,80,false)]});
        try{edit.Commit(1,2,_=>throw new IOException("disk full"));throw new Exception("failed write accepted");}catch(IOException){}
        Check(edit.IsDirty&&edit.Baseline.Sizes[0].Width==72);ModsCustomizationOptions? saved=null;edit.Commit(1,2,value=>saved=value);
        Check(saved!.Sizes[0].Width==120&&!edit.IsDirty);
    }),
    ("positions reject nonfinite and out-of-bounds values", () => {
        Reject(() => ModsCustomizationOptions.Validate(new() { Positions=[new("clock",double.NaN,.5)] }));
        Reject(() => ModsCustomizationOptions.Validate(new() { Positions=[new("clock",1.01,.5)] }));
    }),
    ("duplicate element identities are rejected", () => Reject(() => ModsCustomizationOptions.Validate(new() { Positions=[new("clock",0,0),new("clock",1,1)] }))),
    ("malformed nullable asset fields and invalid crop values are rejected", () => {
        Reject(()=>ModsCustomizationOptions.Validate(new(){ToolbarIcons=[new("downloads",null!)]}));
        Reject(()=>ModsCustomizationOptions.Validate(new(){Shortcuts=[new("first",FocalX:double.NaN)]}));
        Reject(()=>ModsCustomizationOptions.Validate(new(){Shortcuts=[new("first",Zoom:4)]}));
    }),
    ("shape allowlist rejects executable input", () => {
        foreach(var shape in new[]{"soft","circle","square","rectangle","hexagon","star"}) ModsCustomizationOptions.Validate(new(){DefaultShape=shape});
        Reject(() => ModsCustomizationOptions.Validate(new(){DefaultShape="url(javascript:alert(1))"}));
    }),
    ("toolbar assets cannot traverse folders or supply SVG", () => {
        Reject(() => ModsCustomizationOptions.Validate(new(){ToolbarIcons=[new("downloads","../x.png")]}));
        Reject(() => ModsCustomizationOptions.Validate(new(){ToolbarIcons=[new("downloads",new string('a',64)+".svg")]}));
    }),
    ("saved arrays are cloned, not borrowed", () => {
        var positions = new[]{new CanvasPlacement("clock",.1,.2)};
        var edit=new ModsEditSession<ModsCustomizationOptions>(new(){Positions=positions},1,2);
        positions[0]=new("clock",.9,.9);
        Check(edit.Draft.Positions[0].X==.1 && !edit.IsDirty);
    }),
    ("Cancel restores all draft visuals", () => {
        var edit=new ModsEditSession<ModsCustomizationOptions>(new(){DefaultShape="soft"},1,2);
        edit.Update(new(){DefaultShape="star",Positions=[new("clock",.7,.8)]});
        Check(edit.IsDirty);edit.Discard();Check(!edit.IsDirty&&edit.Draft.DefaultShape=="soft"&&edit.Draft.Positions.Length==0);
    }),
    ("removed shortcut visuals reconcile before opening a new draft", () => {
        var options=new ModsCustomizationOptions {
            Positions=[new("clock",.1,.2),new("first",.3,.4),new("deleted",.5,.6)],
            Shortcuts=[new("first","star"),new("deleted","hexagon")]
        };
        var reconciled=options.ForExistingShortcuts(["first"]);
        Check(reconciled.Positions.Length==2 && reconciled.Shortcuts.Length==1);
        Check(reconciled.Shortcuts[0].Id=="first" && options.Shortcuts.Length==2);
    }),
    ("Cancel cannot retire a draft while its Save is running", () => {
        var edit=new ModsEditSession<ModsCustomizationOptions>(new(),1,2);
        edit.Update(new(){DefaultShape="star"});
        using var entered=new ManualResetEventSlim();using var release=new ManualResetEventSlim();
        var writes=0;
        var saving=Task.Run(()=>edit.Commit(1,2,_=>{entered.Set();release.Wait();writes++;}));
        Check(entered.Wait(TimeSpan.FromSeconds(3)));
        try { Check(!edit.TryRetire()); Reject(()=>edit.Update(new())); }
        finally { release.Set();saving.GetAwaiter().GetResult(); }
        Check(writes==1 && edit.TryRetire());
        Reject(()=>edit.Commit(1,2,_=>writes++));Check(writes==1);
    }),
    ("retiring before a queued Save prevents persistence", () => {
        var edit=new ModsEditSession<ModsCustomizationOptions>(new(),1,2);var writes=0;
        Check(edit.TryRetire());Reject(()=>edit.Commit(1,2,_=>writes++));Check(writes==0);
    }),
    ("Save reserves the draft before its worker is queued", () => {
        var edit=new ModsEditSession<ModsCustomizationOptions>(new(),1,2);
        Check(edit.TryBeginSave() && !edit.TryRetire() && !edit.TryBeginSave());
        edit.Commit(1,2,_=>{});Check(edit.IsSaving && !edit.TryRetire());
        edit.FinishSaving();Check(edit.TryRetire());
    }),
    ("failed write keeps draft and baseline", () => {
        var edit=new ModsEditSession<ModsCustomizationOptions>(new(),1,2);edit.Update(new(){DefaultShape="hexagon"});
        try {edit.Commit(1,2,_=>throw new IOException("disk full"));throw new Exception("accepted failed write");}catch(IOException){}
        Check(edit.IsDirty && edit.Baseline.DefaultShape=="soft" && edit.Draft.DefaultShape=="hexagon");
    }),
    ("settings or shortcuts conflict prevents write", () => {
        var edit=new ModsEditSession<ModsCustomizationOptions>(new(),1,2);var writes=0;
        Reject(()=>edit.Commit(2,2,_=>writes++));Reject(()=>edit.Commit(1,3,_=>writes++));Check(writes==0);
    }),
    ("group clamps together at all viewport edges", () => {
        var rects=new[]{new CanvasRect(20,10,50,50),new CanvasRect(90,30,50,50)};
        var move=HomepageCanvasLayout.MoveGroup(rects,1000,-1000,200,150);
        Check(move.X==60&&move.Y==-10);
        Check(rects[1].X+move.X+rects[1].Width==200);
    }),
    ("resized elements remain reachable even in tiny viewports", () => {
        var p=HomepageCanvasLayout.Place(new("clock",1,1),600,220,300,100);
        Check(p.X==0&&p.Y==0);
    }),
    ("normalized positions retain available-travel anchors", () => {
        var p=HomepageCanvasLayout.Place(new("clock",.5,1),100,30,800,600);
        Check(p.X==350&&p.Y==570);
        var n=HomepageCanvasLayout.Normalize("clock",p.X,p.Y,100,30,800,600);
        Check(n.X==.5&&n.Y==1);
    })
};
var failures=0;
foreach(var (name,run) in tests){try{run();Console.WriteLine("PASS: "+name);}catch(Exception e){failures++;Console.WriteLine("FAIL: "+name+" — "+e.Message);}}
Console.WriteLine($"{tests.Length-failures}/{tests.Length} Mods checks passed.");return failures==0?0:1;
static void Check(bool value){if(!value)throw new Exception("Unexpected result");}
static void Reject(Action action){try{action();}catch(ArgumentException){return;}catch(InvalidOperationException){return;}throw new Exception("Invalid input was accepted");}
