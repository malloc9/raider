# Raider

A Windows desktop tool that drives Raid: Shadow Legends accounts on the Plarium Play client, performing routine in-game work without the player.

## Language

**Account**:
One Raid: Shadow Legends player profile, identified by its Raid player ID.
_Avoid_: Profile, user, player

**Instance**:
One running Raid process, logged into one Account. The player starts Instances (several at once, with another tool); Raider discovers and drives them.
_Avoid_: Client, window, game copy

**Chore**:
One self-contained piece of routine in-game work, such as claiming playtime rewards or collecting the Gem Mine.
_Avoid_: Task, job, feature, action

**Routine**:
The Chores switched on for one Account. They always run in the same order, set by Raider and grouped as Collect, Market and summons, Champions, Battles, then Rewards. The order in which they were switched on or saved doesn't matter. Daily quests and quest rewards are claimed last, after everything that makes progress on them.
_Avoid_: Daily, script, macro

**Run**:
One execution of an Account's Routine in the Instance where that Account is logged in, ending in a summary of each Chore's outcome.
_Avoid_: Session, pass, cycle

**Stop (a Run)**:
End a Run before every Chore is attempted. The Chore running is asked to stop at its next step: a battle already started still plays out in Raid, and a short Chore finishes. No further Chore starts. The Chores that finished keep their results, and the Run is shown as stopped, not failed.
_Avoid_: Cancel, abort, kill

**Error log**:
Every error any Run meets, collected in one file across Runs, Accounts and Instances, so they can be looked at and fixed together later: each failed Chore (with its failure snapshot), each problem inside a Chore that still succeeded, and each Run that broke off with an unexpected error. Errors that are the same apart from their numbers share a key, so repeats group together. Collecting never stops a Run.
_Avoid_: Crash log, error report

**Game day**:
The period between two of Raid's daily resets; each Account gets at most one scheduled Run per Game day.
_Avoid_: Day, reset period

## Chores

**Claim playtime rewards**:
Collect the timed playtime gifts whose timers have already finished.

**Claim login rewards**:
Take the gifts Raid hands out for logging in, when they are ready: today's Monthly loyalty reward and the Advent calendar's open days (all of them at once, as the calendar's own "collect all" does). Costs nothing.

**Claim Arena rewards**:
Take the rewards the arenas keep waiting: the weekly Classic Arena league reward, and Live Arena's daily quest, regular quest, daily wins, milestone, season milestone and season top rewards. No battle is fought; Live Arena is real-time and left to the player. Costs nothing.

**Claim Clan rewards**:
Take what the Clan keeps waiting besides its bosses' chests (those are Collect Clan boss rewards): the Clan activity reward, the player's completed Clan quests, and the Hydra and Chimera competition milestone rewards. Nothing when the player is in no Clan. Costs nothing.

**Claim Chore**:
One of Claim login rewards, Claim Arena rewards or Claim Clan rewards. Each reads its reward sources one by one: a source the game shows nothing ready in is passed over, one Raider cannot read is reported and does not stop the others, and each reward is checked again right before it is taken, so a reward gone meanwhile is skipped. A claim the game rejects does not stop the others either; it is simply tried again by the next Run, since nothing is taken that the game does not show ready. The Chore fails only when it could read none of its sources, or when nothing was ready and some source could not be read.
_Avoid_: Collect-all, auto-claim

**Claim quests**:
Collect every completed quest reward on the Daily, Weekly, Monthly and Advanced tabs, plus the Daily and Weekly progress chests.
_Avoid_: Daily quests

**Claim free Shop offers**:
Take Shop offers that cost nothing; nothing priced in real money, gems or silver. Among them are the Shop's free Mystery and Ancient shards, which the Daily quest "Collect a free shard" asks for. The Shop sells gems and packs; it is not the Market.
_Avoid_: Bank (the game's own name for the Shop), free packs

**Buy Market shards**:
Buy every Mystery and Ancient shard in the Market that is priced in silver; shards that cost gems are left alone.

**Buy for the Market quest**:
A step of Do Daily quests. When today's Daily quests ask for Market purchases and the quest is still open after Buy Market shards, buy what it still needs from the Market: a shard when one is for sale, otherwise the cheapest item. Only items priced in silver, in unlocked slots; never anything that costs gems.

**Open Mystery shards**:
A step of Do Daily quests. When today's Daily quests ask for summons and the quest is still open, summon from Mystery shards in the Portal, as many as the quest still needs (and as there are), and stop when it is done. No other shard is opened, and nothing is summoned without the quest.

**Collect Gem Mine**:
Take the gems accumulated in the Gem Mine.

**Guardian Ring**:
The Bastion building where champions train in Training Camp slots and earn levels over time. A red dot on it means a training champion has earned a level.
_Avoid_: Academy (the game's own name for it)

**Level up Guardian Ring champions**:
Apply the levels champions have earned in the Guardian Ring's Training Camp (its "Upgrade to lvl. X" button). Costs nothing.

**Clan check-in**:
Perform the daily Clan check-in.

**Collect Clan boss rewards**:
Take every chest the Clan's bosses have left for the player: Clan Boss, Hydra and Chimera, each difficulty that has one.

**Use free summons**:
Summon from the Portal's free summon tab as many times as the player can pay for it, up to 10 a Run. It is paid in the resource its objectives give, never in silver or gems.

**Play Classic Arena**:
Fight each Classic Arena opponent not fought yet, one by one, on Auto with the last attack team, win or lose, while Classic Arena tokens last; but only opponents whose team has less team power than the attack team. Other opponents are skipped. When every opponent on the list has been fought or skipped, use the free refresh if it is ready, never a paid one. The fights are real battles played on the arena screens, opened from wherever Raid is, and Raid is busy until the Chore ends.

**Play Tag Team Arena**:
Once Tag Team Arena is unlocked for the Account (its required level reached), fight each Tag Team Arena opponent not fought yet, on Auto with the last three teams, win or lose, while Tag Team Arena tokens last; but only where at least 2 of the 3 teams have more team power than the enemy team they face (team 1 against team 1, 2 against 2, 3 against 3). Other opponents are skipped. Free refresh only, never a paid one. Real battles, like Play Classic Arena.

**Fight Clan Boss**:
Use every Clan Boss key on a quick battle against the highest unlocked Clan Boss difficulty where Raid offers quick battle, with the last team used. Played on the Clan Boss screens, like Play Classic Arena; Raid is busy until the Chore ends.


**Level up champions**:
A step of Do Daily quests. When today's Daily quests ask for champion level-ups, feed food champions to another 1★ Common champion, one at a time, until the quest is done; at most 5 a Run. Food is only a 1★ Common champion at level 1 that is not locked, in the main inventory, unmarked, in no team preset and wearing no artifact. When there is no food (or no champion to level), summon from Mystery shards in the Portal, one at a time, until there is; at most 10 summons a Run, and a summoned champion that is not 1★ Common is kept. The fed champions are gone for good.
_Avoid_: Tavern

**Upgrade artifacts**:
A step of Do Daily quests. When today's Daily quests ask for an artifact upgraded to a level and the quest is still open, upgrade an artifact no champion wears, one level at a time, until it reaches that level, and another while the quest wants more: one below that level, the cheapest and the closest to it first. Then, when they ask for artifact upgrades and the quest is still open, upgrade an artifact no champion wears, one level at a time, until it is done. Then, when an open Advanced quest asks for accessory upgrade attempts, do the same with an accessory no champion wears. At most 10 upgrades a Run in all, or 20 while working toward a level. The cheapest first: lowest rank, then rarity, then level, never one at its maximum level. Costs silver, and an upgrade can fail, as in the game.

**Play Dungeons**:
A step of Do Daily quests. When today's Daily quests ask for Dungeon bosses, replay the lowest Dungeon stage already beaten (not a Hard one), on Auto with the last team, until the quest is done. Every Dungeon stage ends in a boss; the lowest one beaten is the surest win and the cheapest. When an open Advanced quest asks for wins on a stage or higher of one Dungeon (such as the Sand Devil's Necropolis), replay the lowest stage beaten at or above that number there first, until it is done; with no stage beaten that high, that quest is left alone. Spends energy only; stops after 2 defeats, 20 battles, or when energy runs out. Real battles, like Play Campaign.

**Play Campaign**:
A step of Do Daily quests. When today's Daily quests ask for Campaign stages, Campaign bosses or spending energy, replay the hardest Campaign boss stage already beaten with 3 stars, on Auto with the last team, until those quests are done. Spends energy only; stops after 2 defeats, 20 battles, or when energy runs out. Real battles, like Play Classic Arena.

**Play Faction Wars**:
Spend each Faction Wars Crypt's daily keys on the highest stage beaten in that Crypt, Crypt after Crypt, on Auto with the last team. Stops on a Crypt when its keys run out or after 2 defeats there. Only the Crypts open today have keys, so the others are passed over. Nothing to do when no Crypt stage has been beaten or no keys are left.
_Avoid_: Fraction Wars (the game's internal name)

**Play Iron Twins Fortress**:
Spend the daily Fortress keys on the highest Iron Twins Fortress stage beaten in a region open today, on Auto with the last team, until the keys run out or after 2 defeats. Nothing to do when no beaten region is open today.
_Avoid_: DoubleAscend (the game's internal name)

**Play Doom Tower**:
Spend the daily Doom Tower silver keys on the highest boss already beaten (Hard before Normal), on Auto with the last team, until the keys run out or after 2 defeats. A beaten regular floor gives nothing when replayed, so regular floors, bosses not yet beaten (gold keys) and Secret Rooms are never played.

**Advanced quest**:
One of the quests on the quest window's Advanced tab: a daily set of harder quests next to the Daily quests, each counting one thing (keys spent, battles won in a place, an action such as an accessory upgrade).
_Avoid_: Advanced task

**Do Daily quests**:
Work on today's Daily quests, then claim them. First its steps run, each only when an open quest needs it: Buy for the Market quest, Open Mystery shards, Level up champions, Upgrade artifacts, Play Dungeons, Play Campaign. Then it reads today's Daily quests, claims the completed ones, and lists each one still open with the Chores that work on it, or says Raider can't do it yet. The steps are not switched on one by one: they come with Do Daily quests. Runs after every other Chore but Claim quests. It also lists today's Advanced quests, what each one counts and how far it is; Claim quests claims them. Which kinds of Daily and Advanced quest Raider can do is listed in docs/daily-quests.md.
_Avoid_: Daily tasks

**Mission**:
One of the game's progression missions, shown by chapter in the Missions window: each asks for one thing (beat a Campaign stage on Hard, clear a Dungeon stage or higher some times, reach an Arena league, ...), and finishing every Mission of a chapter earns the chapter's reward. The game calls them recommended quests.
_Avoid_: Recommended quest, progress mission

**Do Missions**:
Work on the Mission in progress, then claim the Missions that are done and the chapter reward once a whole chapter is. First its steps run, Play Mission Dungeon stages then Play Mission Campaign stages: each plays the stage the Mission in progress of its kind asks for, on Auto with the last team, until that Mission is done. A New Mission waits: the game counts battles only for a Mission it has started, once those before it are done. Two wins that do not move the Mission stop the battles. A stage already beaten is replayed; one not beaten yet is tried once the game has unlocked it; a Mission for a Campaign stage's 3 stars is played with only the strongest 2 champions of the last team, since the game gives 3 stars only to a team of 2 or fewer that loses none; a Keep or Dungeon closed today waits for a day it is open. Spends energy only; stops after 2 defeats, 20 battles, or when energy runs out. Missions that ask for something else (champions, Arena leagues, Clan Boss damage, fusions) are listed but left to the player or the Chores that make that progress. The steps are not switched on one by one: they come with Do Missions. Runs after Do Daily quests, so today's quests get the energy first.