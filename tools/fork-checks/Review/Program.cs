using System.Reflection;
using System.Runtime.Loader;
using Imcodec.Wad;
using Imcodec.ObjectProperty.TypeCache;
using Imlight.Common;
using Imlight.CoreLib.Shared.Behaviors;
using Imlight.CoreLib.Shared.Character;
using Imlight.CoreLib.Shared.Resources;
using Imlight.CoreLib.Shared.Items;
using Imlight.CoreLib.Game;
using Imlight.CoreLib.Game.Spells;
using Imlight.CoreLib.Game.Combat;
using Imlight.CoreLib.Game.BotPlayers;
using Imlight.CoreLib.WizardData.Models.Player;

var server=Path.GetFullPath("Server");
var bots=Path.GetFullPath(args[0]);
Directory.SetCurrentDirectory("Trio/Review");
AssemblyLoadContext.Default.Resolving += (ctx,n) => File.Exists(Path.Combine(server,n.Name+".dll")) ? ctx.LoadFromAssemblyPath(Path.Combine(server,n.Name+".dll")) : null;
var capLine=File.ReadLines(Path.Combine(server,"Config","Imlight.ini")).SkipWhile(l=>l.Trim()!="[Character]").Skip(1)
    .TakeWhile(l=>!l.Trim().StartsWith("[")).Single(l=>l.Split('=')[0].Trim()=="MaxLevel");
File.WriteAllText("local.ini","[Logging]\nLogLevel=ERROR\n[Database]\nSpiralDBExtraPath="+Path.Combine(server,"spiraldb-extra")+"\n[Locale]\nLanguage=en-US\n[Character]\n"+capLine+"\n");
Environment.SetEnvironmentVariable("IMLIGHT_LOG_PATH",Path.GetFullPath("test.log"));
ConfigurationManager.Initialize(Path.GetFullPath("local.ini"));
using var root=File.OpenRead(Directory.GetFiles(Path.Combine(server,"wad-files"),"Root*.wad").First());
var flags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static;
typeof(RootArchiveLoader).GetField("s_rootWad",flags).SetValue(null, ArchiveParser.Parse(root));
typeof(RootArchiveLoader).GetProperty("IsLoaded",flags).SetValue(null,true);
var loadContext = new AssemblyLoadContext("TrioReview",isCollectible:true);
using var image = new MemoryStream(File.ReadAllBytes(bots));
using var symbols = new MemoryStream(File.ReadAllBytes(Path.ChangeExtension(bots,".pdb")));
var dll=loadContext.LoadFromStream(image,symbols);
System.Type Find(string name) => dll.GetTypes().Single(t=>t.Name==name);
var cmd=Find("CommandTrio");
var kit=Find("TrioKit");
var role=Find("BotGear").GetMethod("StyleOf",flags);
var situation=Find("BotCards").GetNestedType("Situation",BindingFlags.NonPublic).GetField("Unknown",flags).GetValue(null);
var side=(BotSide)Activator.CreateInstance(Find("BotsSide"));
if(!side.Commands().Any(c=>c.GetType()==cmd)) throw new Exception("Command not registered");
var schools=new[]{MagicSchool.Storm,MagicSchool.Life,MagicSchool.Balance,MagicSchool.Fire,MagicSchool.Ice,MagicSchool.Death,MagicSchool.Myth};
int index=0;
foreach(var s in schools){
    MagicSchool[] Pick(string text)=>(MagicSchool[])cmd.GetMethod("Choose",flags).Invoke(null,[text,s]);
    foreach(var mode in new[]{"","support","attack"}){
        var pick=Pick(mode);
        if(pick.Distinct().Count()!=3||pick.Contains(s))throw new Exception(mode);
    }
    if(Pick("leave").Length!=0||Pick("fire fire")!=null||Pick("fire life death storm")!=null||Pick("test")!=null||Pick(s.ToString())?.Single()!=s)throw new Exception("command");
    if(Pick(string.Join(" ",schools.Where(k=>k!=s).Take(3))).Length!=3)throw new Exception("custom");
    for(int l=1;l<=200;l++){
        var g=(IEnumerable<uint>)kit.GetMethod("Gear",flags).Invoke(null,[s.ToString(),l]);
        if(g.Distinct().Count()!=8)throw new Exception("gear");
    }
}
Console.WriteLine("OK commands and progression");
var mockDb=Imlight.CoreLib.WizardData.Databases.PlayerDatabase.Instance;
mockDb.GetType().BaseType.GetField("_store", BindingFlags.Instance|BindingFlags.NonPublic)
    .SetValue(mockDb,new Raven.Client.Documents.DocumentStore());
var resources = new Imlight.Director.ResourceContainer();
var top=MagicLevelsConfig.MaxLevel;
Console.WriteLine($"Server {capLine}, effective level cap = {top}");
if(top<1||top>255)throw new Exception("no level data");
var parse=cmd.GetMethod("Parse",flags);
(MagicSchool[] Schools,string Mode,byte Level,bool Preset)? ReadArgs(string words,MagicSchool own) =>
    ((MagicSchool[],string,byte,bool)?)parse.Invoke(null,[words,own,36]);
int tested=0;
foreach(var own in schools) {
    var party=string.Join(' ',schools.Where(s=>s!=own).Take(3)).ToLowerInvariant();
    foreach(var mode in new[]{"","support","attack",party,party.Split(' ')[0]}) {
        var standard=ReadArgs(mode,own)??throw new Exception("default level");
        if(standard.Preset||standard.Level!=36 || standard.Mode!=mode)throw new Exception("default changed");
        foreach(var number in Enumerable.Range(1,top).Select(l=>l.ToString()).Append("MAX")) {
            foreach(var words in new[]{mode+" "+number,number+" "+mode}) {
                if(number is not ("60" or "100" or "190")){if(ReadArgs(words,own)!=null)throw new Exception("accepted "+words);tested++;continue;}
                var parsed=ReadArgs(words,own)??throw new Exception("parse "+words);
                if(!parsed.Preset||parsed.Level!=int.Parse(number)||parsed.Mode!=mode||
                    !standard.Schools.SequenceEqual(parsed.Schools))throw new Exception("party mismatch "+words);
                tested++;
            }
        }
    }
    foreach(var invalid in new[]{"0","-1","1.5","999999999999999",(top+1).ToString(),"attack 0","max 1","1 2","leave 50","max leave","60 100","060","+60","leave 60",own+" 45","storm storm 20","test 1"}) {
        if(ReadArgs(invalid,own)!=null)throw new Exception("accepted "+invalid);
    }
}
Console.WriteLine($"PASS {tested} level arguments, invalid inputs and default level");
if(args.Contains("--survey")) {
    foreach(var name in new[]{"Tempest","Storm Lord","Meteor Strike","Blizzard","Humongofrog","Sandstorm","Deer Knight","Ship of Fools","Ratatoskr's Spin","Forest Lord","Scarecrow","Frost Giant","Power Nova","Orthrus","Feint","Potent Trap","Sharpened Blade","Gargantuan","Colossal","Epic","Minor Blessing","736547457","850870997","912758508","Balanceblade","Bladestorm","Tower Shield","Sprite","Fairy","Satyr","Helping Hands","Spirit Blade","Elemental Blade","Legion Shield","Stormblade","Iceblade","Lifeblade","Fireblade","Deathblade","Mythblade"}) {
        var spell=uint.TryParse(name,out var id)?SpellFactory.GetSpell(id):SpellFactory.GetSpell(name);
        if(spell==null){Console.WriteLine("Missing "+name);continue;}
        var t=(Imcodec.ObjectProperty.TypeCache.SpellTemplate)CoreObjectFactory.GetCoreTemplate(spell.m_templateID);
        var card=Find("BotCards").GetMethod("CardOf",flags).Invoke(null,[spell.m_templateID]);
        Console.WriteLine($"{t.m_name} {spell.m_templateID} valid={card!=null} lvl={t.m_levelRestriction} {spell.m_pipCost.m_spellRank} "+string.Join(",",CombatEnchantments.Leaves(t.m_effects).Select(e=>$"{e.m_effectType} {e.m_effectTarget} {e.m_effectParam} {e.m_numRounds} {e.m_sDamageType}")));
    }
    return;
}
var crowd = Activator.CreateInstance(situation.GetType(), "", false, 3);
int compact=0;
// Expected player spell templates in level order (60, 100, 190). IDs distinguish item cards with identical titles.
var playerHits=new Dictionary<MagicSchool,(uint Fast,uint Heavy)[]> {
    [MagicSchool.Storm]=[(1569112959,82896576),(1569112959,2083489096),(1569112959,2083501384)],
    [MagicSchool.Fire]=[(729953007,921541606),(1706979711,755100426),(2109632895,755493642)],
    [MagicSchool.Ice]=[(126627734,1003408089),(430827441,539146807),(430827453,539277879)],
    [MagicSchool.Myth]=[(1272123051,1862621819),(1346338373,1475630138),(1345945157,938759226)],
    [MagicSchool.Balance]=[(1829994384,2062835293),(1456833677,36388315),(1456833805,36376027)],
    [MagicSchool.Death]=[(1104648001,41441599),(1193322679,968794660),(1595975863,968795044)],
    [MagicSchool.Life]=[(1781467837,1408643162),(1273441699,1209680054),(1273438627,1209811126)]
};
var forbidden=Find("BotCards").GetMethod("IsDevSpell",flags);
foreach(var l in new[]{60,100,190}) foreach(var s in schools) foreach(var same in new[]{false,true})
foreach(var bossFight in new[]{false,true}) foreach(var count in new[]{1,3}) foreach(var attack in new[]{true,false}) {
    var helper=Wizard.NewBot(BotIds.CharIdOf(900000+(++index)),s,new WizardCharacterBehavior(),0,(byte)l);
    var fight=Activator.CreateInstance(situation.GetType(),same?s.ToString():"",bossFight,count);
    kit.GetMethod("Equip",flags).Invoke(null,[helper,s,l,role.Invoke(null,[attack?"Storm":s.ToString()]),fight,true]);
    var ids=helper.SpellbookBehavior.SpellList.SelectMany(c=>Enumerable.Repeat((uint)c.m_templateID,(int)c.m_quantity)).ToArray();
    var list=ids.Select(i=>RewrittenAI.Read(SpellFactory.GetSpell(i))).ToList();
    var expected=l==60?"Gargantuan":l==100?"Colossal":"Epic";
    var pair=playerHits[s][l==60?0:l==100?1:2];
    var cheap=l==190&&s is not (MagicSchool.Death or MagicSchool.Life)?3:2;
    if(ids.Count(i=>i==pair.Fast)!=cheap||ids.Count(i=>i==pair.Heavy)!=4-cheap||
       ids.Count(i=>i==912758508)!=(l>=100&&s==MagicSchool.Life&&bossFight&&same?0:1))
        throw new Exception($"Player attacks or Dragonblade {s} {l} {bossFight} {same}");
    if(ids.Any(i=>(bool)forbidden.Invoke(null,[i]))||list.Count(x=>x.Hit&&x.HitsAll)!=4||list.Any(x=>x.Hit&&!x.HitsAll)||
       !list.Any(x=>x.Name=="Feint")||!list.Any(x=>x.Name==s+"blade")||list.Count(x=>x.Name==expected)!=3||
       list.Any(x=>x.Name=="Sharpened Blade")!=(l>=100)||list.Count(x=>x.Name.EndsWith(" Prism"))!=(same&&s!=MagicSchool.Balance?1:0)||
       list.Any(x=>x.Name=="Satyr")!=(s==MagicSchool.Life)||list.Any(x=>x.Name=="Minor Blessing")!=(s==MagicSchool.Life)||
       list.Any(x=>x.Name=="Reshuffle")!=bossFight||list.Count>14||helper.EquipmentBehavior.EquippedItems.Count!=8)
        throw new Exception($"Preset {l} {s}: "+string.Join(",",list.Select(x=>x.Name)));
    foreach(var hit in list.Where(x=>x.Hit)) {
        var spell=SpellFactory.GetSpell(hit.Id);
        if(!CombatEnchantments.Enchant(spell,SpellFactory.GetSpell(expected)))throw new Exception("incompatible hit "+hit.Name);
    }
    CombatCheck.Presets.Add((helper,s,l,bossFight,same,count));
    compact++;
}
Console.WriteLine($"PASS compact decks {compact}");
if(args.Contains("--moves")) {
    await CombatCheck.Run(side);
    return;
}
var outfit=kit.GetMethod("Outfit",flags);
var tactics=Find("TrioSpells");
int changes=0, kits=0;
var gearScore=Find("BotGear").GetMethod("Score",flags);
var gearRead=Find("BotGear").GetMethod("Read",flags);
var canWear=Find("BotGear").GetMethod("CanWear",flags);
foreach(var s in schools) foreach(var mode in new[]{role.Invoke(null,[s.ToString()]),role.Invoke(null,["Storm"])}.Distinct()) {
    for(int l=1;l<=200;l++) {
        var standard=(IEnumerable<uint>)kit.GetMethod("Gear",flags).Invoke(null,[s.ToString(),l]);
        var selected=((IEnumerable<uint>)outfit.Invoke(null,[s.ToString(),l,mode])).ToArray();
        if(selected.Distinct().Count()!=8)throw new Exception("incomplete outfit");
        foreach(var pair in standard.Zip(selected)) {
            var piece=gearRead.Invoke(null,[pair.Second]);
            if(!(bool)canWear.Invoke(null,[piece,s.ToString(),l]))throw new Exception("unwearable");
            if(pair.First==pair.Second)continue;
            var baseline=gearRead.Invoke(null,[pair.First]);
            if((double)gearScore.Invoke(null,[piece,s.ToString(),mode])<=(double)gearScore.Invoke(null,[baseline,s.ToString(),mode]))throw new Exception("gear regression");
            changes++;
        }
        kits++;
    }
}
Console.WriteLine($"PASS role equipment {kits} kits, {changes} slot changes");
var complete=tactics.GetMethod("Complete",flags);
var isDev=Find("BotCards").GetMethod("IsDevSpell",flags);
var enchants=new[]{(50,"Strong"),(52,"Giant"),(56,"Monstrous"),(58,"Gargantuan"),(64,"Colossal"),(110,"Epic")};
var boss=Activator.CreateInstance(situation.GetType(), "Death", true, 3);
int books=0;
foreach(var s in schools) for(int l=1;l<=200;l++) {
    var deck=new Dictionary<uint,int>{{SpellFactory.GetSpell("Imp").m_templateID,3}};
    complete.Invoke(null,[deck,s.ToString(),l,role.Invoke(null,[s.ToString()]),boss,24]);
    var names=deck.Keys.Select(id=>RewrittenAI.ReadTemplate(id).Name).ToList();
    var enchant=enchants.LastOrDefault(x=>x.Item1<=l).Item2;
    if(deck.Values.Sum()>24 || deck.Keys.Any(id=>(bool)isDev.Invoke(null,[id])) ||
       names.SingleOrDefault(n=>enchants.Any(x=>x.Item2==n))!=enchant ||
       names.Contains(s+"blade")!=(l>=3) || names.Contains(s+" Prism")!=(l>=12&&s!=MagicSchool.Balance) ||
       names.Contains("Mass "+s+" Prism")!=(l>=70&&s!=MagicSchool.Balance) ||
       names.Contains("Dragonblade - Pet")!=(l>=20) || deck.GetValueOrDefault(912758508u)>2 ||
       names.Contains("Bladestorm")!=(s==MagicSchool.Balance&&l>=30) ||
       names.Contains("Tower Shield")!=(s==MagicSchool.Ice) ||
       names.Contains("Minor Blessing")!=(s==MagicSchool.Life) ||
       names.Contains("Sprite")!=(s==MagicSchool.Life&&l>=10) ||
       names.Contains("Satyr")!=(s==MagicSchool.Life&&l>=26) ||
       names.Contains("Feint")!=(l>=22) || names.Contains("Amplify")!=(l>=52) ||
       names.Contains("Fortify")!=(l>=52 && l<110) || names.Contains("Brace")!=(l>=110) ||
       names.Contains("Cleanse Charm")!=(s==MagicSchool.Storm&&l>=20) ||
       names.Contains("Pierce")!=(s==MagicSchool.Myth&&l>=20) ||
       names.Contains("Shatter")!=(s==MagicSchool.Myth&&l>=40))throw new Exception($"book {s} {l}: {string.Join(",",names)}");
    books++;
}
Console.WriteLine($"PASS utility decks {books}");
foreach (var s in schools) {
    var helper = Wizard.NewBot(BotIds.CharIdOf(1000000000+(++index)),s,new WizardCharacterBehavior(),0,100);
    kit.GetMethod("Equip",flags).Invoke(null,[helper,s,100,role.Invoke(null,[s.ToString()]),crowd,false]);
    var deck = helper.SpellbookBehavior.SpellList.Select(x=>RewrittenAI.Read(SpellFactory.GetSpell((uint)x.m_templateID))).ToList();
    if (!deck.Any(x=>x is {Hit:true, HitsAll:true})) throw new Exception("No AoE for "+s);
    foreach(var hit in deck.Where(x=>x is {Hit:true,HitsAll:true})) {
        var template=(Imcodec.ObjectProperty.TypeCache.SpellTemplate)CoreObjectFactory.GetCoreTemplate(hit.Id);
        Console.WriteLine("Targets "+hit.Shown+": "+string.Join(",",CombatEnchantments.Leaves(template.m_effects).Select(e=>e.m_effectTarget).Distinct()));
    }
    Console.WriteLine($"Crowd {s}: "+string.Join(", ",deck.Where(x=>x is {Hit:true}).Select(x=>$"{x.Shown} {x.Rank}{(x.HitsAll?"*":"")}")));
}
var levels=args.Contains("--all-levels")?Enumerable.Range(1,top):new[]{1,30,60,100,150,179,180,181,182,183,184,185,186,187,188,189,190};
var modeled=0;
foreach(var l in levels.Select(v=>(byte)v))foreach(var s in schools){
    var w=Wizard.NewBot(BotIds.CharIdOf(1000000000+(++index)),s,new WizardCharacterBehavior(),0,l);
    kit.GetMethod("Equip",flags).Invoke(null,[w,s,(int)l,role.Invoke(null,[s.ToString()]),situation,false]);
    var obj=WizardObjectLoader.GetPlayerGameObject(w);
    var equipped=w.EquipmentBehavior.EquippedItems;
    var socketed=equipped.Sum(i=>JewelSockets.GetPairs(i).Count());
    if(l==180) {
        var battleWizard=Wizard.NewBot(BotIds.CharIdOf(80000000+(int)Array.IndexOf(schools,s)),s,new WizardCharacterBehavior(),0,l);
        kit.GetMethod("Equip",flags).Invoke(null,[battleWizard,s,(int)l,role.Invoke(null,[s.ToString()]),crowd,false]);
        CombatCheck.Books[s]=battleWizard.SpellbookBehavior.SpellList.SelectMany(card=>Enumerable.Repeat((uint)card.m_templateID,(int)card.m_quantity)).ToArray();
        if(!CombatCheck.Books[s].Contains(912758508u)||!CombatCheck.Books[s].Contains(SpellFactory.GetSpell(s+"blade").m_templateID))
            throw new Exception("missing blades "+s);
        if(CombatCheck.Books[s].Any(id=>(bool)isDev.Invoke(null,[id])))throw new Exception("dev card");
    }
    var spec=(IEnumerable<uint>)outfit.Invoke(null,[s.ToString(),(int)l,role.Invoke(null,[s.ToString()])]);
    var diff=spec.Except(equipped.Select(i=>i.m_templateID.MParts.TemplateId));
    var serializer=new Imcodec.CoreObject.CoreObjectSerializer(versionable:false, behaviors:Imcodec.ObjectProperty.SerializerFlags.None);
    if(!serializer.Serialize(obj, Imcodec.ObjectProperty.PropertyFlags.Prop_Public | Imcodec.ObjectProperty.PropertyFlags.Prop_Transmit | Imcodec.ObjectProperty.PropertyFlags.Prop_AuthorityTransmit, out var payload))throw new Exception("serialization");
    Console.WriteLine($"{s} {l}: {equipped.Count} items {socketed} jewels {w.SpellbookBehavior.SpellList.Count} cards {w.GameStats.m_currentHitpoints} hp, {payload.Length} bytes, missing=[{string.Join(",",diff)}]");
    if(MagicLevelsConfig.GetPlayerLevelInfo(s,l)==null||w.MagicSchoolBehavior.Level!=l||w.GameStats.Level!=l||
        w.GameStats.m_currentHitpoints<=0||w.SpellbookBehavior.SpellList.Count==0||equipped.Count!=8||diff.Any()||obj.m_templateID!=1) throw new Exception($"wizard {s} {l}");
    modeled++;
}
Console.WriteLine("PASS equipped and serialized "+modeled);
var readPiece=Find("BotGear").GetMethod("Read",flags);
var seen=new HashSet<uint>();
foreach(var s in schools) for(int l=1;l<=200;l++) {
    foreach(var id in (IEnumerable<uint>)kit.GetMethod("Gear",flags).Invoke(null,[s.ToString(),l])) {
        if(!seen.Add(id))continue;
        var piece=readPiece.Invoke(null,[id]);
        if(piece==null)throw new Exception($"REJECTED {s} {l} {id} {CoreObjectFactory.FileNameOf(id)}");
    }
}
Console.WriteLine($"Checked {seen.Count} unique pieces.");
await CombatCheck.Run(side);






