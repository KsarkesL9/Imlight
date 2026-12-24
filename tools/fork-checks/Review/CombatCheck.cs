using Akka.Actor;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Imlight.CoreLib.Game;
using Imlight.CoreLib.Game.Combat;
using Imlight.CoreLib.Game.Spells;
using Imlight.CoreLib.Game.Commands;
using Imlight.CoreLib.Game.BotPlayers;
using Imlight.CoreLib.Game.Zone.Core;
using Imlight.CoreLib.Game.Zone.Components;
using Imlight.CoreLib.Shared.Packets;
using Imlight.CoreLib.Shared.Behaviors;
using Imlight.CoreLib.WizardData.Models.Player;
using Imcodec.MessageLayer.Generated;
using Imcodec.ObjectProperty.TypeCache;
using ActorSystem=Akka.Actor.ActorSystem;

internal static class CombatCheck {
    private static void Set(object o,string field,object value) {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
        var t=o.GetType();
        if(t.GetField(field,flags) is { } f) f.SetValue(o,value);
        else t.GetProperty(field,flags).SetValue(o,value);
    }
    private static readonly Channel<string> Answers=Channel.CreateUnbounded<string>();
    private static int removed;
    internal static readonly Dictionary<MagicSchool,uint[]> Books=new();
    internal static readonly List<(Wizard Wizard, MagicSchool School, int Level,bool Boss,bool Same,int Count)> Presets=new();
    private sealed class OfflineWizard:ReceiveActor {
        public OfflineWizard(Wizard wizard,WizClientObject obj){
            Receive<CHARACTER_103_PROTOCOL.MSG_QUERYACTIVEWIZARD>(_=>Sender.Tell(
                new CHARACTER_103_PROTOCOL.MSG_CHARACTER{Wizard=wizard,WizardGameObject=obj}));
            ReceiveAny(_=>{});
        }
    }
    private static async Task CheckMoves(BotSide side, CombatDuelComponent d, CombatDuelSubCircle[] circles,IActorRef host,int preset=0) {
        var decide=side.GetType().Assembly.GetTypes().Single(t=>t.Name=="BotTactics")
            .GetMethod("Decide",BindingFlags.Static|BindingFlags.NonPublic);
        var resolver=new Imlight.CoreLib.Game.Combat.CombatResolver(d.Duel,circles);
        resolver.Reset();
        var owner=circles[4];
        var storm=circles[5];
        var life=circles[6];
        foreach (var i in new[]{0,1,2}) {
            var dummy=Wizard.NewBot(BotIds.CharIdOf(9000+i),MagicSchool.Fire,new WizardCharacterBehavior(),0,50);
            Set(circles[i],"ParticipantObject",new WizClientObject{m_globalID=(ulong)(9000+i),m_templateID=2});
            Set(circles[i],"ParticipantGameStats",dummy.GameStats);
            dummy.GameStats.m_currentHitpoints=i==0?1:4000;
        }
        foreach (var c in circles.Where(c=>c.Occupied)) {
            c.AddedToDuel=true;
            Set(c,"CombatParticipant",new CombatParticipant{m_primaryMagicSchoolID=(int)c.ParticipantGameStats.m_schoolID,m_pipCount=new PipCount{m_genericPips=7}});
            c._combatDeck=new CombatDeck([],[],7);
        }
        var active=circles.Where(c=>c.Occupied).ToList();
        Spell Resolve(string n)=>n=="Dragonblade - Pet"?SpellFactory.GetSpell(912758508u):SpellFactory.GetSpell(n);
        var failures=new List<string>();
        int tests=0;
        object Check(string test,CombatDuelSubCircle bot,byte pips,int expected,int target,params string[] cards) {
            bot.CombatParticipant.m_pipCount.m_genericPips=pips;
            bot._combatDeck=new CombatDeck([],[],7);
            var hand=cards.Select(n=>Resolve(n)??throw new Exception("missing "+n)).ToList();
            Set(bot._combatDeck,"LastGivenHand",hand);
            Func<CombatDuelSubCircle,bool> isBot=c=>c.SlotIndex>=5;
            var choice=decide.Invoke(null,[bot,active,resolver,-1,isBot,null]);
            object Value(string key)=>choice.GetType().GetProperty(key).GetValue(choice);
            Console.WriteLine(test+": "+choice);
            tests++;
            if(expected<0 ? Value("Move").ToString()!="Pass" :
                Value("Move").ToString()!="Cast"||(int)Value("Card")!=expected||(int)Value("Target")!=target) {
                Console.WriteLine("FAIL "+test);
                failures.Add(test);
            }
            return choice;
        }
        if(preset>0) {
            Set(d,"CombatResolver",resolver);
            d._awaitingCombatMoves=true;
            d.Duel.m_duelPhase=kDuelPhase.kPhase_Planning;
            var gear=side.GetType().Assembly.GetTypes().Single(t=>t.Name=="BotGear");
            var style=gear.GetMethod("StyleOf",BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,["Storm"]);
            var execute=d.BotState.GetType().GetMethod("PlayHelper",BindingFlags.NonPublic|BindingFlags.Instance);
            foreach(var e in circles.Take(3)) e.CombatParticipant.m_pipCount.m_genericPips=0;
            void HP(int a,int b,int c=0) {
                circles[0].ParticipantGameStats.m_currentHitpoints=a;
                circles[1].ParticipantGameStats.m_currentHitpoints=b;
                circles[2].ParticipantGameStats.m_currentHitpoints=c;
            }
            void Cast(object choice,string name,string enchant) {
                execute.Invoke(d.BotState,[storm,choice,active,preset,style]);
                var spell=resolver.GetQueuedAction(storm)?.Spell;
                if(spell?.m_templateID!=Resolve(name).m_templateID||spell.m_enchantment!=(enchant==""?0:Resolve(enchant).m_templateID))
                    throw new Exception($"preset queue {name} + {enchant}, got {spell?.m_templateID} + {spell?.m_enchantment}");
                d.Duel.m_roundNum++;
                resolver.Reset();
            }
            var enhancement=preset==60?"Gargantuan":preset==100?"Colossal":"Epic";
            var normal=RewrittenAI.Estimate(RewrittenAI.Read(Resolve("Storm Lord")),storm,circles[0]);
            HP(normal+10,normal+10);
            var finish=Check("damage enchant is lethal",storm,7,1,-1,"Stormblade","Storm Lord",enhancement);
            Cast(finish,"Storm Lord",enhancement);
            HP(1,0);
            Check("single target area",storm,7,2,-1,"Stormblade","Thunder Snake","Storm Lord");
            Check("quick tempest",storm,3,1,-1,"Stormblade","Tempest","Storm Lord");
            Check("no empty tempest",storm,0,-1,-1,"Tempest");
            Check("boss deck refill",storm,7,0,5,"Reshuffle");
            var absorb=new SpellEffect{m_sDamageType="All",m_effectType=kSpellEffects.kAbsorbDamage,m_paramPerRound=normal+5};
            circles[0]._hangingEffects.Add(absorb);
            HP(50,1);
            Check("absorb affects calculation",storm,7,0,5,"Stormblade","Storm Lord");
            if(absorb.m_paramPerRound!=normal+5)throw new Exception("planning used absorb");
            circles[0]._hangingEffects.Clear();
            HP(normal+normal/4,1);
            resolver.AddCombatMove(CombatMoveType.Attack,owner,circles[0],Resolve("Feint"));
            Check("planned trap enough",storm,7,1,-1,"Stormblade","Storm Lord","Feint");
            resolver.Reset();
            circles[0].ParticipantObject.m_templateID=35099;
            HP(100000,1,1);
            Check("clear all minions despite surviving boss",storm,7,1,-1,"Stormblade","Storm Lord","Feint");
            HP(100000,1,100000);
            Check("do not confuse one minion with all",storm,7,0,5,"Stormblade","Storm Lord");
            HP(100000,0);
            Check("no minions still buff",storm,7,0,5,"Stormblade","Storm Lord");
            var projection=side.GetType().Assembly.GetTypes().Single(t=>t.Name=="TrioDamage")
                .GetMethod("Predict",BindingFlags.Static|BindingFlags.NonPublic);
            var amount=(int)projection.Invoke(null,[RewrittenAI.Read(Resolve("Storm Lord")),storm,circles[0],new List<SpellEffect>(),0,false,0,0]);
            HP(amount*100/30,100000);
            Check("boss hit at threshold",storm,7,1,-1,"Stormblade","Storm Lord");
            HP(amount*100/30+1,100000);
            Check("below threshold buff",storm,7,0,5,"Stormblade","Storm Lord");
            Check("enchant crosses threshold",storm,7,1,-1,"Stormblade","Storm Lord",enhancement);
            HP(amount*2,0);
            Check("boss solo hit",storm,7,1,-1,"Stormblade","Storm Lord");
            Check("no pips cannot hit boss",storm,3,0,5,"Stormblade","Storm Lord");
            circles[0].ParticipantObject.m_templateID=2;
            var recycle=side.GetType().Assembly.GetTypes().Single(t=>t.Name=="TrioSpells").GetMethod("Discards",BindingFlags.Static|BindingFlags.NonPublic);
            life._combatDeck=new CombatDeck([new CombatDeckSpellData{TemplateId=Resolve("Forest Lord").m_templateID,Quantity=1}],[],7);
            Set(life._combatDeck,"LastGivenHand",new[]{"Minor Blessing","Satyr","Lifeblade","Feint","Potent Trap","Epic","Colossal"}.Select(Resolve).ToList());
            var discarded=(List<int>)recycle.Invoke(null,[life,active,style,-1]);
            if(discarded.Count!=1||discarded[0]<4)throw new Exception("preset stalled hand");
            life._combatDeck.DropFromHand(life.GetSpellFromLastHand((byte)discarded[0]));
            life._combatDeck.GetHand();
            if(!life._combatDeck.LastGivenHand.Any(c=>RewrittenAI.Read(c).HitsAll)) throw new Exception("failed to draw area");
            HP(100000,100000,100000);
            Check("save for area",life,5,-1,-1,"Forest Lord","Imp");
            var health=owner.ParticipantGameStats.m_currentHitpoints;
            owner.ParticipantGameStats.m_currentHitpoints=health/3;
            Check("life heals owner",life,7,1,4,"Forest Lord","Satyr","Lifeblade");
            owner.ParticipantGameStats.m_currentHitpoints=health;
            var friendHP=storm.ParticipantGameStats.m_currentHitpoints;
            storm.ParticipantGameStats.m_currentHitpoints=friendHP/3;
            Check("life heals helper",life,7,2,5,"Forest Lord","Lifeblade","Minor Blessing");
            storm.ParticipantGameStats.m_currentHitpoints=friendHP;
            var multi=Check("blade benefits three",storm,7,0,5,"Stormblade","Feint","Storm Lord","Sharpened Blade");
            Cast(multi,"Stormblade",preset==60?"":"Sharpened Blade");
            HP(1,100000);
            var single=Check("feint on strong survivor",storm,7,1,1,"Stormblade","Feint","Storm Lord","Potent Trap");
            Cast(single,"Feint",preset==60?"":"Potent Trap");
            Check("end setup despite removal",storm,7,2,-1,"Stormblade","Feint","Storm Lord");
            d.Duel.m_roundNum+=3;
            HP(1,1);
            var original=storm.ParticipantGameStats;
            int sampled=0,withArea=0,gearInHands=0,enchanted=0,raw=0,retained=0,smallest=100,largest=0;
            int early=0,earlyGear=0,schoolChecks=0,fireChecks=0;
            var actualCasts=new HashSet<uint>();
            foreach(var (sample,school,l,isBoss,same,foeCount) in Presets.Where(x=>x.Level==preset)) {
                var obj=WizardObjectLoader.GetPlayerGameObject(sample);
                var body=AgentBridge.Actors.ActorOf(Props.Create(()=>new OfflineWizard(sample,obj)));
                var seat=new CombatDuelSubCircle(d,1,0,default,5){SlotType=CombatSlotType.Player};
                seat.AssignParticipant(body,obj);
                var deck=seat._combatDeck;
                var sb=sample.SpellbookBehavior;
                var main=sb.SpellList.Sum(c=>(int)c.m_quantity);
                var retainedCopies=deck.TotalCardCount-main;
                raw+=sb.TemporarySpells.Count;
                retained+=retainedCopies;
                if(sb.TemporarySpells.Count<1||retainedCopies is <0 or >1||deck.TotalCardCount is <10 or >14||deck.VaultTotalCount!=0)
                    throw new Exception($"unexpected engine deck {l} {school} {main}+{retainedCopies} gear={sb.TemporarySpells.Count}");
                smallest=Math.Min(smallest,deck.TotalCardCount);
                largest=Math.Max(largest,deck.TotalCardCount);
                var all=deck.AllCards.SelectMany(pair=>Enumerable.Repeat(pair.Id,pair.Copies)).ToArray();
                if(all.Count(id=>RewrittenAI.Read(SpellFactory.GetSpell(id)).HitsAll)!=4)throw new Exception("combat deck attacks");
                var fast=all.Select(id=>RewrittenAI.Read(SpellFactory.GetSpell(id))).Count(c=>c.HitsAll&&c.Rank<=4);
                bool needsOrb=school is MagicSchool.Life or MagicSchool.Death;
                if(fast!=(l==190&&!needsOrb?3:2))throw new Exception($"wrong number of cheap AoEs {school} {l}");
                if(!isBoss&&!same&&foeCount==1)Console.WriteLine($"ENGINE {l} {school} gear {sb.TemporarySpells.Count} -> {retainedCopies}, total {deck.TotalCardCount}");
                Set(storm,"ParticipantGameStats",sample.GameStats);
                storm.CombatParticipant.m_primaryMagicSchoolID=(int)school;
                PipCount WithPips(int worth)=>new PipCount {
                    m_genericPips=(byte)(worth-(needsOrb?2:0)),
                    m_lifePips=(byte)(school==MagicSchool.Life?1:0),
                    m_deathPips=(byte)(school==MagicSchool.Death?1:0)
                };
                storm.CombatParticipant.m_pipCount=WithPips(7);
                storm._combatDeck=deck;
                circles[0].ParticipantObject.m_templateID=isBoss?35099u:2u;
                HP(isBoss&&foeCount>1?100000:1,foeCount>1?1:0,foeCount>1?1:0);
                if(needsOrb) {
                    var attacks=all.Distinct().Select(id=>RewrittenAI.Read(SpellFactory.GetSpell(id))).Where(x=>x.HitsAll).OrderBy(x=>x.Rank).ToArray();
                    if(seat.ArchmasteryRating<=0||seat.ArchmasterySchool!=(uint)school)throw new Exception($"orb {school} {l}");
                    for(int turn=0;turn<8&&!seat.HasSchoolPipsForSpell(attacks[0].Spell);turn++)
                        seat.DoPipGain(seat.ArchmasteryRating);
                    if(!seat.HasSchoolPipsForSpell(attacks[0].Spell))throw new Exception($"no school pip {school} {l}");
                    Set(deck,"LastGivenHand",attacks.Select(a=>a.Spell).ToList());
                    Func<CombatDuelSubCircle,bool> companion=c=>c.SlotIndex>=5;
                    foreach(var (mana,expectedIndex) in new[]{(new PipCount{m_genericPips=7},1),(WithPips(4),0),
                            (new PipCount{m_genericPips=4},-1),(WithPips(3),-1)}) {
                        storm.CombatParticipant.m_pipCount=mana;
                        var pick=decide.Invoke(null,[storm,active,resolver,-1,companion,null]);
                        int chosen=pick.GetType().GetProperty("Move").GetValue(pick).ToString()=="Cast"?
                            (int)pick.GetType().GetProperty("Card").GetValue(pick):-1;
                        if(chosen!=expectedIndex)throw new Exception($"school pip {school} {l} expected {expectedIndex} got {pick}");
                    }
                    storm.CombatParticipant.m_pipCount=WithPips(7);
                    schoolChecks++;
                }
                if(school==MagicSchool.Fire) {
                    var dragon=all.Select(id=>RewrittenAI.Read(SpellFactory.GetSpell(id))).First(x=>x.HitsAll&&x.Rank==7);
                    int Forecast()=>(int)projection.Invoke(null,[dragon,storm,circles[0],new List<SpellEffect>(),0,false,0,0]);
                    int hit=Forecast();
                    dragon.BaseDamage+=10000; // Direct damage must come from the template, ignoring future ticks.
                    if(hit<=0||Forecast()!=hit)throw new Exception($"Fire Dragon forecast {l}");
                    dragon.BaseDamage-=10000;
                    fireChecks++;
                }
                for(int i=0;i<100;i++) {
                    deck.LastGivenHand.Clear();
                    deck.Reshuffle();
                    deck.GetHand();
                    var cards=deck.LastGivenHand;
                    if(cards.Count!=7 || cards.Any(c=>c.m_itemCard&&RewrittenAI.Read(c).Name!=school+"blade - Amulet"))
                        throw new Exception("unexpected gear card");
                    if(cards.Any(c=>c.m_itemCard))gearInHands++;
                    Func<CombatDuelSubCircle,bool> bot=c=>c.SlotIndex>=5;
                    var decision=decide.Invoke(null,[storm,active,resolver,-1,bot,null]);
                    object Field(string key)=>decision.GetType().GetProperty(key).GetValue(decision);
                    sampled++;
                    if(cards.Any(c=>RewrittenAI.Read(c).HitsAll)) {
                        withArea++;
                        if(cards.Any(c=>RewrittenAI.Read(c).Name==enhancement))enchanted++;
                        if(Field("Move").ToString()!="Cast"||!RewrittenAI.Read(cards[(int)Field("Card")]).HitsAll)
                            throw new Exception($"missed lethal area {school} {l} {decision}");
                    }
                    storm.CombatParticipant.m_pipCount=WithPips(4);
                    var quick=decide.Invoke(null,[storm,active,resolver,-1,bot,null]);
                    object Quick(string key)=>quick.GetType().GetProperty(key).GetValue(quick);
                    var selected=Quick("Move").ToString()=="Cast"?cards[(int)Quick("Card")]:null;
                    if(selected!=null&&!storm.HasPipsForSpell(selected))throw new Exception("illegal 4-pip decision "+quick);
                    if(cards.Any(c=>RewrittenAI.Read(c).HitsAll&&storm.HasPipsForSpell(c))) {
                        early++;
                        if(cards.Any(c=>c.m_itemCard))earlyGear++;
                        if(selected==null||!RewrittenAI.Read(selected).HitsAll)throw new Exception("missed fast AoE "+quick);
                    }
                    storm.CombatParticipant.m_pipCount=WithPips(7);
                }
                // Send each distinct attack through the real discard / enchant / cast path at least once.
                foreach(var id in all.Distinct().Where(id=>RewrittenAI.Read(SpellFactory.GetSpell(id)).HitsAll&&actualCasts.Add(id))) {
                    var hit=SpellFactory.GetSpell(id);
                    Set(deck,"LastGivenHand",new List<Spell>{Resolve(enhancement),hit,Resolve(school+"blade")});
                    Func<CombatDuelSubCircle,bool> bot=c=>c.SlotIndex>=5;
                    var chosenHit=decide.Invoke(null,[storm,active,resolver,-1,bot,null]);
                    execute.Invoke(d.BotState,[storm,chosenHit,active,preset,style]);
                    if(resolver.GetQueuedAction(storm)?.Spell!=hit||hit.m_enchantment!=Resolve(enhancement).m_templateID)
                        throw new Exception($"bad queue {school} {l} {id} {chosenHit}");
                    d.Duel.m_roundNum++;
                    resolver.Reset();
                }
                AgentBridge.Actors.Stop(body);
            }
            if(actualCasts.Count!=14||schoolChecks!=32||fireChecks!=16)throw new Exception("incomplete attack coverage");
            Console.WriteLine($"PASS player spells {preset}: {schoolChecks} school pip checks, {fireChecks} direct damage checks");
            Console.WriteLine($"PASS 4 pips {preset}: {early}/{sampled} immediate hits including {earlyGear} hands with gear, {actualCasts.Count} distinct attacks queued with enchant");
            if(gearInHands==0&&preset!=100)throw new Exception("missing gear draws");
            circles[0].ParticipantObject.m_templateID=2;
            Console.WriteLine($"PASS engine {preset}: sizes={smallest}-{largest} gear={raw}->{retained} handsWithGear={gearInHands} area+enchant={enchanted}");
            Set(storm,"ParticipantGameStats",original);
            if(failures.Count>0)throw new Exception("preset failures "+string.Join(",",failures));
            Console.WriteLine($"PASS preset {preset}: {tests} decisions, {sampled} hands, {withArea} lethal AoE");
            d._awaitingCombatMoves=false;
            return;
        }
        Check("three enemies",storm,7,1,-1,"Thunder Snake","Storm Lord");
        circles[2].ParticipantGameStats.m_currentHitpoints=0;
        Check("two enemies",storm,7,1,-1,"Thunder Snake","Storm Lord");
        Check("weak single vs area",life,7,1,-1,"Imp","Forest Lord");
        Check("two area spells",storm,7,1,-1,"Blizzard","Storm Lord");
        foreach (var (helper,school,spell) in new[]{(storm,MagicSchool.Fire,"Sun Serpent"),(life,MagicSchool.Death,"Avenging Fossil")}) {
            var participant=helper.CombatParticipant;
            var original=helper.ParticipantGameStats.m_schoolID;
            helper.ParticipantGameStats.m_schoolID=(uint)school;
            participant.m_primaryMagicSchoolID=(int)school;
            participant.m_pipCount.m_powerPips=5;
            Check("mixed "+spell,helper,0,1,1,"Thunder Snake",spell);
            participant.m_pipCount.m_powerPips=0;
            participant.m_primaryMagicSchoolID=0;
            helper.ParticipantGameStats.m_schoolID=original;
        }
        Check("insufficient pips",storm,1,0,0,"Thunder Snake","Storm Lord");
        var hp=owner.ParticipantGameStats.m_currentHitpoints;
        owner.ParticipantGameStats.m_currentHitpoints=1;
        Check("heal first",life,7,0,4,"Satyr","Forest Lord");
        owner.ParticipantGameStats.m_currentHitpoints=hp;
        circles[1].ParticipantGameStats.m_currentHitpoints=0;
        Check("one enemy",storm,7,0,0,"Thunder Snake","Storm Lord");
        Console.WriteLine("PASS AoE");
        var enemy=circles[0];
        var second=circles[1];
        var balance=circles[7];
        foreach(var c in active) {
            c.CombatParticipant.m_pipCount.m_genericPips=0;
            c.CombatParticipant.m_primaryMagicSchoolID=(int)c.ParticipantGameStats.m_schoolID;
            c._combatDeck.LastGivenHand.Clear();
        }
        enemy.ParticipantGameStats.m_currentHitpoints=8000;
        second.ParticipantGameStats.m_currentHitpoints=8000;
        Check("prepare blade",storm,5,2,5,"Thunder Snake","Storm Lord","Stormblade");
        Check("one pip short",storm,6,-1,-1,"Thunder Snake","Storm Lord");
        Check("aura before area",storm,5,2,-1,"Thunder Snake","Storm Lord","Amplify");
        SpellEffect Effect(string n) {
            var s=Resolve(n);
            var t=(SpellTemplate)Imlight.CoreLib.Shared.Resources.CoreObjectFactory.GetCoreTemplate(s.m_templateID);
            var e=CombatEnchantments.Leaves(t.m_effects).First();
            return new SpellEffect{m_effectType=e.m_effectType,m_effectParam=e.m_effectParam,m_sDamageType=e.m_sDamageType,
                m_spellTemplateID=s.m_templateID,m_numRounds=e.m_numRounds,m_disposition=e.m_disposition};
        }
        storm._hangingEffects.Add(Effect("Amplify"));
        Check("do not recast aura",storm,5,-1,-1,"Thunder Snake","Storm Lord","Amplify");
        storm._hangingEffects.Clear();
        var full=storm.ParticipantGameStats.m_currentHitpoints;
        storm.ParticipantGameStats.m_currentHitpoints=full/4;
        Check("defensive aura",storm,7,0,-1,"Fortify","Storm Lord");
        storm.ParticipantGameStats.m_currentHitpoints=full;
        owner._hangingEffects.Add(Effect("Weakness"));
        Check("cleanse weakness",storm,7,1,4,"Storm Lord","Cleanse Charm");
        owner._hangingEffects.Clear();
        Check("avoid empty cleanse",storm,7,0,-1,"Storm Lord","Cleanse Charm");
        second.ParticipantGameStats.m_currentHitpoints=0;
        enemy._hangingEffects.Add(Effect("Tower Shield"));
        Check("pierce single shield",storm,4,0,0,"Pierce","Shatter","Thunder Snake");
        enemy._hangingEffects.Add(Effect("Tower Shield"));
        Check("shatter multiple shields",storm,4,1,0,"Pierce","Shatter","Thunder Snake");
        enemy._hangingEffects.Clear();
        enemy._hangingEffects.Add(Effect("Feint"));
        Check("leave trap intact",storm,4,2,0,"Pierce","Shatter","Thunder Snake");
        enemy._hangingEffects.Clear();
        var resist=(int)MagicSchools.GetMagicSchool("Storm").m_schoolIndex;
        foreach(var e in new[]{enemy,second}) {
            e.ParticipantGameStats.m_dmgReducePercent=Enumerable.Repeat(0f,20).ToList();
            e.ParticipantGameStats.m_dmgReducePercent[resist]=0.95f;
        }
        Check("resistance",storm,7,0,0,"Storm Prism","Thunder Snake");
        enemy._hangingEffects.Add(Effect("Storm Prism"));
        Check("existing prism",storm,7,1,0,"Storm Prism","Thunder Snake");
        enemy._hangingEffects.Clear();
        second.ParticipantGameStats.m_currentHitpoints=8000;
        Check("mass conversion",storm,7,1,-1,"Storm Prism","Mass Storm Prism","Storm Lord");
        foreach(var e in new[]{enemy,second})e.ParticipantGameStats.m_dmgReducePercent[resist]=0;
        Check("no unnecessary prism",storm,7,2,-1,"Storm Prism","Mass Storm Prism","Storm Lord");
        second.ParticipantGameStats.m_currentHitpoints=0;
        owner.ParticipantGameStats.m_currentHitpoints=hp*8/10;
        Check("no premature heal",life,7,1,0,"Satyr","Imp");
        enemy.CombatParticipant.m_pipCount.m_genericPips=7;
        Check("predict pip burst",life,7,0,4,"Satyr","Imp");
        enemy.CombatParticipant.m_pipCount.m_genericPips=0;
        owner._hangingEffects.Add(new SpellEffect{m_effectType=kSpellEffects.kDamageOverTime,m_paramPerRound=hp/4,m_numRounds=1});
        Check("predict damage over time",life,7,0,4,"Satyr","Imp");
        owner._hangingEffects.Clear();
        resolver.AddCombatMove(CombatMoveType.Attack,enemy,owner,SpellFactory.GetSpell("Storm Lord"));
        Check("predict queued damage",life,7,0,4,"Satyr","Imp");
        resolver.Reset();
        owner.ParticipantGameStats.m_currentHitpoints=0;
        Check("revive caller",life,7,0,4,"Satyr","Imp");
        owner.ParticipantGameStats.m_currentHitpoints=hp;
        enemy.ParticipantObject.m_templateID=35099;
        if(!RewrittenAI.IsBoss(enemy))throw new Exception("boss data");
        Check("feint boss",balance,4,1,0,"Scarab","Feint");
        enemy._hangingEffects.Add(Effect("Feint"));
        Check("avoid duplicate feint",balance,4,0,0,"Scarab","Feint");
        enemy._hangingEffects.Clear();
        resolver.AddCombatMove(CombatMoveType.Attack,storm,enemy,SpellFactory.GetSpell("Feint"));
        Check("avoid planned feint",balance,4,0,0,"Scarab","Feint");
        resolver.Reset();
        enemy.ParticipantObject.m_templateID=2;
        enemy.ParticipantGameStats.m_currentHitpoints=1;
        second.ParticipantGameStats.m_currentHitpoints=1000;
        resolver.AddCombatMove(CombatMoveType.Attack,storm,enemy,SpellFactory.GetSpell("Thunder Snake"));
        Check("different target",life,7,0,1,"Imp");
        second.ParticipantGameStats.m_currentHitpoints=0;
        Check("avoid overkill",life,7,-1,-1,"Imp");
        resolver.Reset();
        owner.ParticipantGameStats.m_currentHitpoints=hp/4;
        resolver.AddCombatMove(CombatMoveType.Attack,storm,owner,SpellFactory.GetSpell("Satyr"));
        Check("no duplicate heal",life,7,1,0,"Satyr","Imp");
        owner.ParticipantGameStats.m_currentHitpoints=hp;
        resolver.Reset();
        Console.WriteLine("PASS tactics");
        Set(d,"CombatResolver",resolver);
        d._awaitingCombatMoves=true;
        d.Duel.m_duelPhase=kDuelPhase.kPhase_Planning;
        var kit=side.GetType().Assembly.GetTypes().Single(t=>t.Name=="BotGear");
        var role=kit.GetMethod("StyleOf",BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,["Storm"]);
        var play=d.BotState.GetType().GetMethod("PlayHelper",BindingFlags.NonPublic|BindingFlags.Instance);
        enemy.ParticipantGameStats.m_currentHitpoints=5000;
        second.ParticipantGameStats.m_currentHitpoints=5000;
        const string extra="Dragonblade - Pet";
        Check("blade before ready area",storm,7,0,5,"Stormblade",extra,"Storm Lord");
        storm._hangingEffects.Add(Effect("Stormblade"));
        Check("second distinct boost",storm,7,1,5,"Stormblade",extra,"Storm Lord");
        Check("do not repeat blade",storm,7,1,-1,"Stormblade","Storm Lord");
        storm._hangingEffects.Add(Effect(extra));
        Check("two buffs then group",storm,7,2,-1,"Amplify","Thunder Snake","Storm Lord");
        second.ParticipantGameStats.m_currentHitpoints=1;
        Check("no area available",storm,7,1,1,"Amplify","Thunder Snake");
        storm._hangingEffects.Clear();
        second.ParticipantGameStats.m_currentHitpoints=0;
        Check("single target setup",storm,7,0,5,"Stormblade","Thunder Snake");
        storm._hangingEffects.Add(Effect("Stormblade"));
        storm._hangingEffects.Add(Effect(extra));
        Check("single target strike",storm,7,1,0,"Stormblade","Thunder Snake");
        storm._hangingEffects.Clear();
        second.ParticipantGameStats.m_currentHitpoints=1;
        enemy.ParticipantGameStats.m_currentHitpoints=1;
        Check("lethal area skips setup",storm,7,1,-1,"Stormblade","Storm Lord");
        second.ParticipantGameStats.m_currentHitpoints=10000;
        enemy.ParticipantGameStats.m_currentHitpoints=10000;
        Check("life prepares at full HP",life,7,0,6,"Lifeblade","Forest Lord","Satyr");
        owner.ParticipantGameStats.m_currentHitpoints=hp/3;
        Check("life prioritizes owner over buff",life,7,2,4,"Lifeblade","Forest Lord","Satyr");
        Check("life low pips",life,1,2,4,"Lifeblade","Satyr","Minor Blessing");
        var savedStats=storm.ParticipantGameStats;
        var iceWizard=Wizard.NewBot(BotIds.CharIdOf(6884),MagicSchool.Ice,new WizardCharacterBehavior(),0,180);
        Set(storm,"ParticipantGameStats",iceWizard.GameStats);
        storm.CombatParticipant.m_primaryMagicSchoolID=(int)MagicSchool.Ice;
        Check("ice shields before setup",storm,7,2,4,"Iceblade","Blizzard","Tower Shield","Satyr");
        Check("ice team shield",storm,7,2,-1,"Iceblade","Blizzard","Legion Shield");
        owner._hangingEffects.Add(Effect("Tower Shield"));
        Check("ice avoids duplicate",storm,7,0,5,"Iceblade","Blizzard","Tower Shield");
        owner._hangingEffects.Clear();
        owner.ParticipantGameStats.m_currentHitpoints=hp;
        Check("ice healthy owner",storm,7,0,5,"Iceblade","Blizzard","Tower Shield");
        Set(storm,"ParticipantGameStats",savedStats);
        storm.CombatParticipant.m_primaryMagicSchoolID=(int)MagicSchool.Storm;
        Check("balance stacks on itself",balance,7,0,7,"Balanceblade","Sandstorm");
        resolver.AddCombatMove(CombatMoveType.Attack,owner,owner,Resolve("Iceblade"));
        Check("balance recognizes player choice",balance,7,0,4,"Balanceblade","Sandstorm");
        resolver.Reset();
        resolver.AddCombatMove(CombatMoveType.Attack,owner,life,Resolve("Iceblade"));
        Check("blade aimed elsewhere",balance,7,0,7,"Balanceblade","Sandstorm");
        resolver.Reset();
        owner._hangingEffects.Add(Effect("Iceblade"));
        Check("balance recognizes active buffs",balance,7,0,4,"Balanceblade","Sandstorm");
        owner._hangingEffects.Add(Effect("Balanceblade"));
        Check("balance stacks different buff",balance,7,1,4,"Balanceblade",extra,"Sandstorm");
        resolver.AddCombatMove(CombatMoveType.Attack,owner,enemy,Resolve("Blizzard"));
        Check("balance stops buffing attacking owner",balance,7,0,7,"Balanceblade","Sandstorm");
        resolver.Reset();
        owner._hangingEffects.Clear();
        foreach(var (s,areaName) in new[]{(MagicSchool.Storm,"Storm Lord"),(MagicSchool.Fire,"Meteor Strike"),
            (MagicSchool.Ice,"Blizzard"),(MagicSchool.Death,"Scarecrow"),(MagicSchool.Life,"Forest Lord"),
            (MagicSchool.Myth,"Humongofrog"),(MagicSchool.Balance,"Sandstorm")}) {
            var sample=Wizard.NewBot(BotIds.CharIdOf(7000+(int)Array.IndexOf(Enum.GetValues<MagicSchool>(),s)),s,new WizardCharacterBehavior(),0,180);
            Set(storm,"ParticipantGameStats",sample.GameStats);
            storm.CombatParticipant.m_primaryMagicSchoolID=(int)s;
            storm._hangingEffects.Clear();
            var bladeName=s+"blade";
            int first=s==MagicSchool.Balance?1:0;
            var chain=new[]{bladeName,extra,areaName,"Thunder Snake"};
            Check(s+" first",storm,7,first,5,chain);
            storm._hangingEffects.Add(Effect(chain[first]));
            Check(s+" second",storm,7,1-first,5,chain);
            storm._hangingEffects.Add(Effect(chain[1-first]));
            Check(s+" group strike",storm,7,2,-1,chain);
        }
        storm._hangingEffects.Clear();
        Set(storm,"ParticipantGameStats",savedStats);
        storm.CombatParticipant.m_primaryMagicSchoolID=(int)MagicSchool.Storm;
        var discards=side.GetType().Assembly.GetTypes().Single(t=>t.Name=="TrioSpells").GetMethod("Discards",BindingFlags.Static|BindingFlags.NonPublic);
        Set(life._combatDeck,"LastGivenHand",new[]{"Minor Blessing","Sprite","Satyr","Lifeblade",extra,"Epic","Colossal"}.Select(Resolve).ToList());
        var drops=(List<int>)discards.Invoke(null,[life,active,role,-1]);
        if(drops.Count==0||drops.Count>2||drops.Contains(2))throw new Exception("stalled hand");
        Console.WriteLine("PASS stalled hand recovery");
        for(int i=0;i<2;i++) {
            d.Duel.m_roundNum++;
            var setup=Check("preparation round "+i,storm,7,0,5,"Stormblade","Storm Lord");
            play.Invoke(d.BotState,[storm,setup,active,180,role]);
            if(resolver.GetQueuedAction(storm)?.Spell?.m_templateID!=Resolve("Stormblade").m_templateID)throw new Exception("setup not queued");
            resolver.Reset();
        }
        d.Duel.m_roundNum++;
        Check("buff removed twice, still attack",storm,7,1,-1,"Stormblade","Storm Lord");
        Check("save accumulated buffs for near AoE",storm,6,-1,-1,"Stormblade","Storm Lord","Thunder Snake");
        var action=Check("preparing combo",storm,7,5,-1,"Storm Prism","Strong","Stormblade","Stormblade","Colossal","Storm Lord","Thunder Snake");
        var actual=storm._combatDeck.LastGivenHand[5];
        var sw=System.Diagnostics.Stopwatch.StartNew();
        play.Invoke(d.BotState,[storm,action,active,100,role]);
        sw.Stop();
        var cast=resolver.GetQueuedAction(storm)?.Spell;
        Console.WriteLine($"Combo {cast?.m_templateID} enchant={cast?.m_enchantment} hand={storm._combatDeck.LastGivenHand.Count}, {sw.ElapsedMilliseconds}ms");
        if(cast!=actual||cast.m_enchantment!=SpellFactory.GetSpell("Colossal").m_templateID||
            storm._combatDeck.LastGivenHand.Count!=4)throw new Exception("click sequence");
        Console.WriteLine("PASS server discard / enchant / cast");
        var comboTimes=new List<double>();
        var tiers=new[]{(49,""),(50,"Strong"),(52,"Giant"),(56,"Monstrous"),(58,"Gargantuan"),(64,"Colossal"),(110,"Epic")};
        for(int i=0;i<35;i++) {
            resolver.Reset();
            d.Duel.m_roundNum++;
            var (lv,name)=tiers[i%tiers.Length];
            var cards=new[]{"Storm Prism","Strong","Giant","Monstrous","Gargantuan","Colossal","Epic","Storm Lord"}.ToList();
            cards.RemoveAt(1+(i%6));
            if(name!=""&&!cards.Contains(name))cards[1]=name;
            if(i%2==0)cards.Reverse();
            var list=cards.Select(n=>SpellFactory.GetSpell(n)).ToList();
            Set(storm._combatDeck,"LastGivenHand",list);
            Func<CombatDuelSubCircle,bool> isBot=c=>c.SlotIndex>=5;
            var current=decide.Invoke(null,[storm,active,resolver,-1,isBot,null]);
            sw.Restart();
            play.Invoke(d.BotState,[storm,current,active,lv,role]);
            sw.Stop();
            comboTimes.Add(sw.Elapsed.TotalMilliseconds);
            var attack=resolver.GetQueuedAction(storm)?.Spell;
            if(attack?.m_templateID!=actual.m_templateID||attack.m_enchantment!=(name==""?0:SpellFactory.GetSpell(name).m_templateID))
                throw new Exception($"combo level {lv} wanted {name} got {attack?.m_enchantment}");
        }
        comboTimes.Sort();
        Console.WriteLine($"PASS 35 combos median={comboTimes[17]:F2}ms p95={comboTimes[33]:F2}ms max={comboTimes[^1]:F2}ms");
        resolver.Reset();
        if(Books.Count>0) {
            var random=new Random(462);
            int total=0,casts=0,passes=0,areas=0;
            var chosen=new[]{(storm,MagicSchool.Storm),(life,MagicSchool.Life),(balance,MagicSchool.Balance)};
            for(int run=0;run<240;run++) {
                resolver.Reset();
                foreach(var e in circles.Take(3)) {
                    e.ParticipantGameStats.m_currentHitpoints=e.SlotIndex<=run%3?random.Next(10,10000):0;
                    e.CombatParticipant.m_pipCount.m_genericPips=(byte)random.Next(0,8);
                }
                owner.ParticipantGameStats.m_currentHitpoints=random.Next(1,hp+1);
                foreach(var (bot,s) in chosen) {
                    var book=Books[s].ToArray();
                    random.Shuffle(book);
                    var hand=book.Take(7).Select(id=>SpellFactory.GetSpell(id)).ToList();
                    Set(bot._combatDeck,"LastGivenHand",hand);
                    bot.CombatParticipant.m_pipCount=new PipCount{m_powerPips=(byte)random.Next(1,8)};
                }
                foreach(var (bot,s) in chosen) {
                    Func<CombatDuelSubCircle,bool> isBot=c=>c.SlotIndex>=5;
                    var turn=decide.Invoke(null,[bot,active,resolver,-1,isBot,null]);
                    object Read(string key)=>turn.GetType().GetProperty(key).GetValue(turn);
                    total++;
                    if(Read("Move").ToString()=="Pass"){passes++;continue;}
                    if(Read("Move").ToString()!="Cast")throw new Exception("unexpected flee");
                    var pick=bot.GetSpellFromLastHand((byte)(int)Read("Card"));
                    var on=(int)Read("Target");
                    if(pick==null||!bot.HasPipsForSpell(pick)||on>=8||on< -1||on>=0&&!circles[on].IsAlive)throw new Exception("illegal action "+turn);
                    if(RewrittenAI.Read(pick).HitsAll)areas++;
                    casts++;
                    resolver.AddCombatMove(CombatMoveType.Attack,bot,on<0?bot:circles[on],pick);
                }
            }
            Console.WriteLine($"PASS sampled hands {total}, cast={casts}, pass={passes}, area={areas}");
        }
        if(failures.Count>0)throw new Exception("failures "+string.Join(", ",failures));
        Console.WriteLine($"PASS {tests} decisions");
        var latency=new List<double>();
        for(int i=0;i<10;i++) {
            resolver.Reset();
            d.Duel.m_roundNum++;
            owner.ParticipantGameStats.m_currentHitpoints=hp;
            foreach(var e in circles.Take(3))e.ParticipantGameStats.m_currentHitpoints=e==circles[2]?0:1;
            foreach(var (a,name) in new[]{(storm,"Storm Lord"),(life,"Forest Lord"),(balance,"Sandstorm")}) {
                a.CombatParticipant.m_pipCount=new PipCount{m_genericPips=7};
                Set(a._combatDeck,"LastGivenHand",new List<Spell>{SpellFactory.GetSpell(name)});
            }
            var completion=new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously);
            host.Tell(new TimeMove(d,owner,completion));
            latency.Add(await completion.Task.WaitAsync(TimeSpan.FromSeconds(6)));
            if(resolver.GetQueuedAction(storm)?.Spell?.m_templateID!=actual.m_templateID ||
                resolver.GetQueuedAction(life) is not { Spell:null } || resolver.GetQueuedAction(balance) is not { Spell:null })
                throw new Exception("actor coordination");
        }
        Console.WriteLine($"PASS 10 actor rounds: min={latency.Min():F1}ms median={latency.Order().ElementAt(5):F1}ms max={latency.Max():F1}ms");
        d._awaitingCombatMoves=false;
    }
    private sealed record TimeMove(CombatDuelComponent Duel,CombatDuelSubCircle Owner,TaskCompletionSource<double> Completion);
    internal sealed class Host:ReceiveActor,IWithTimers {
        public ITimerScheduler Timers {get;set;}
        private ushort next=3;
        public Host(){
            TimeMove timing=null;
            var sw=new System.Diagnostics.Stopwatch();
            Receive<TimeMove>(m=>{
                timing=m;
                sw.Restart();
                m.Duel.ReceiveCombatMove(new COMBAT_106_PROTOCOL.MSG_ACTORCOMBATMOVE { Actor=m.Owner.ParticipantActor,MoveType=(byte)CombatMoveType.Pass });
            });
            Receive<BotDoorMessage>(m=>{
                if(timing==null)return;
                BotDoor.Side.DuelMessage(timing.Duel,m.Payload);
                if(m.Payload.GetType().Name=="BotThink") {
                    timing.Completion.TrySetResult(sw.Elapsed.TotalMilliseconds);
                    timing=null;
                }
            });
            Receive<ZONE_102_PROTOCOL.MSG_GETRESERVEDMOBILEID>(_=>Sender.Tell(new ZONE_102_PROTOCOL.MSG_GETRESERVEDMOBILEIDRSP{MobileID=++next}));
            Receive<ZONE_102_PROTOCOL.MSG_RELEASEMOBILEID>(_=>Interlocked.Increment(ref removed));
            Receive<EXTENDEDBASE_2_PROTOCOL.MSG_SERVERMESSAGE>(msg=>Answers.Writer.TryWrite((string)msg.Message));
            Receive<ComponentMessage>(m=>{
                if(m.Message is BotDoorMessage msg) {
                    var d=(CombatDuelComponent)m.Component;
                    d.Timers=Timers;
                    BotDoor.Side.DuelMessage(d,msg.Payload);
                }
            });
            ReceiveAny(_=>{});
        }
    }
    internal static async Task Run(BotSide side) {
        using var system=ActorSystem.Create("TrioOffline",Akka.Configuration.ConfigurationFactory.ParseString("akka.loglevel=ERROR"));
        try {
            AgentBridge.Actors=system;
            BotDoor.Install(side,"review");
            var host=system.ActorOf(Props.Create(()=>new Host()));
            var session=system.ActorOf(Props.Create(()=>new Host()));
            var zone=system.ActorOf(Props.Create(()=>new Host()));
            var entity=(ZoneEntity)RuntimeHelpers.GetUninitializedObject(typeof(ZoneEntity));
            Set(entity,"ZoneRef",zone);
            Set(entity,"ActiveGameObject",new WizClientObject { m_globalID=50005UL });
            var d=new CombatDuelComponent(entity);
            var target=new ComponentActorRef((IInternalActorRef)host,d);
            d.AttachTo(target);
            Set(d,"_ref",target);
            Set(d,"_tutorialDirector",new TutorialDuelDirector(d,"WizardCity/WC_Hub"));
            Set(d,"Duel",new Duel { m_duelID=50005UL,m_roundNum=2,m_flatParticipantList=[] });
            var circles=Enumerable.Range(0,8).Select(i=>new CombatDuelSubCircle(d,1,0,default,i){SlotType=i<4?CombatSlotType.Creature:CombatSlotType.Player}).ToArray();
            Set(d,"SubCircles",circles);
            var w=Wizard.NewBot(1234,MagicSchool.Ice,new WizardCharacterBehavior(),0,180);
            w.Zone="WizardCity/WC_Hub";
            var obj=WizardObjectLoader.GetPlayerGameObject(w);
            var ctx=new CommandContext {Character=w,CharacterObject=obj,ZoneActor=zone,SessionActor=session};
            var cmd=side.Commands().Single(c=>c.GetType().Name=="CommandTrio");
            async Task<string> Send(params object[] args) {
                if(!cmd.Execute("trio",ctx,args))throw new Exception("command rejected");
                var reply=await Answers.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(16));
                Console.WriteLine("reply "+reply);
                return reply;
            }
            if(!(await Send()).Contains("PvE"))throw new Exception("outside battle");
            var mine=circles[4];
            Set(mine,"ParticipantObject",obj);
            Set(mine,"ParticipantActor",session);
            Set(mine,"ParticipantGameStats",w.GameStats);
            mine.AddedToDuel=true;
            d._isActive=true;
            CombatDuelComponent.s_playerBattles[w.GameObjectID]=(d,DateTime.UtcNow);
            if(!(await Send("fire","life","death")).Contains("level 180")||d.PlayerCount!=4)throw new Exception("join");
            if(!(await Send()).Contains("already"))throw new Exception("duplicate");
            if(!(await Send("leave")).Contains("dismissed")||d.PlayerCount!=1)throw new Exception("leave");
            await Task.Delay(350);
            if(removed!=3)throw new Exception("mobile IDs "+removed);
            int released=3;
            var top=Imlight.CoreLib.Shared.Character.MagicLevelsConfig.MaxLevel;
            foreach(var bad in new[]{"0",(top+1).ToString(),"leave 50","1 2","storm storm 60","180","max","75","110 support"}) {
                if(!(await Send(bad.Split(' ').Cast<object>().ToArray())).Contains("60|100|190")||d.PlayerCount!=1)throw new Exception("bad argument "+bad);
            }
            foreach(var (input,l,count) in new[]{("ice 60",60,1),("storm life 100",100,2),("attack 190",190,3),
                ("100 support",100,3),("fire life death 60",60,3),(top.ToString(),top,3)}) {
                var response=await Send(input.Split(' ').Cast<object>().ToArray());
                var joined=circles.Skip(5).Where(c=>c.Occupied).ToList();
                if(!response.Contains($"level {l})")||joined.Count!=count||joined.Any(c=>c.ParticipantGameStats?.Level!=l)
                    ||w.MagicSchoolBehavior.Level!=180||w.GameStats.Level!=180)
                    throw new Exception($"wrong party {input}, levels="+string.Join(",",joined.Select(c=>c.ParticipantGameStats?.Level)));
                if(!(await Send("leave")).Contains("dismissed")||d.PlayerCount!=1)throw new Exception("level leave");
                released+=count;
                for(int i=0;i<50&&removed!=released;i++)await Task.Delay(20);
                if(removed!=released)throw new Exception("level cleanup "+removed);
            }
            Console.WriteLine("PASS summon levels / modes / owner unchanged / invalid inputs / dismissal");
            foreach(var level in new[]{60,100,190}) {
                if(!(await Send(level.ToString())).Contains($"level {level})")||d.PlayerCount!=4)throw new Exception("preset party");
                await CheckMoves(side,d,circles,host,level);
                if(!(await Send("leave")).Contains("dismissed")||d.PlayerCount!=1)throw new Exception("preset leave");
                released+=3;
                for(int i=0;i<50&&removed!=released;i++)await Task.Delay(20);
                if(removed!=released) throw new Exception("preset cleanup");
            }
            if(!(await Send()).Contains("level 180")||d.PlayerCount!=4)throw new Exception("default");
            await CheckMoves(side,d,circles,host);
            d._isActive=false;
            await Task.Delay(1500);
            if(removed!=released+3)throw new Exception("cleanup "+removed);
            Console.WriteLine("PASS party join / duplicate / dismiss / default / end");
        } finally {
            await system.Terminate();
        }
    }
}

