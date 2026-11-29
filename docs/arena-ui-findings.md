# Classic Arena screens: findings

These come from probing Raid live with `GET /raider/ui-probe` while each screen was open, on 2026-11-28.

## Reaching screens

Each screen and dialog is a `Client.MVVM.Base.View.BaseView` MonoBehaviour, and its view model is in `Context`. `UnityEngine.Object.FindObjectsOfType(BaseView)` returns the active views.

The interop proxies type every `Context` as the interface `IContext`. To see the real class, read it from the native pointer (`Il2CppReflection.RealTypeName`). Then cast to that class (`AsRealType`) to use its own members.

## The four screens

| Screen | Dialog view | Context | What matters |
|---|---|---|---|
| Opponent list | `[DV] ArenaDialog` | `ArenaDialogContext` | `_currentTab` = Battle; `Close()` |
| | `…/Tabs/Battle_h` | `ArenaDialog.ArenaBattleTabContext` | `_opponents` (10), `_freeRefreshAvailable`, `OnRefreshClick()` |
| | one per opponent row | `ArenaDialog.CurrentOpponentContext` | `_opponent` (ArenaOpponent), `_playable`, `_startPrice`, `OnStartClick()` |
| Team selection | `[DV] ArenaHeroesSelectionDialog` | `HeroesSelectionDialog.HeroesSelectionArenaDialogContext` | Opens with the last attack team (4 slots filled); `BattleButtonEnabled`, `StartBattleClick()`, `SelectedHeroIds()` |
| Battle | `[DV] BattleHUD`, `BattleView` | `ECS.ViewModel.BattleHUDContext`, `ECS.ViewModel.BattleView.ClientBattleViewContext` | `_isAutoEnabled` (true), `OnChangeModeHit()` toggles Auto, speed 2 |
| Result | `[DV] BattleFinishArenaDialog` | `BattleFinishDialog.BattleFinishArenaDialogContext` | `_battleResultType` (BattleResultType: Victory 1, Defeat 2, Draw 3), `_rewardPoints`, `_enemyUserName`, `OnContinueClick()` |

## Game state the Chore reads directly

| What | Where |
|---|---|
| Classic Arena tokens | `UserWrapper.Account.AccountData.Resources.Tokens` |
| Whether a fight can be paid for | `Account.IsEnough(price)` |
| Opponents | `UserWrapper.Arena.ArenaData.Opponents` (`GetOpponents()` is a lazy query that throws "Collection was modified"); `Status` is None 0, Defeated 1, Won 2 |
| Opponent on cooldown | `Arena.IsOpponentOnCooldown(opponent)` |
| Free refresh | `ArenaBattleTabContext._freeRefreshAvailable` (true while `_freeRefreshTimeLeft` is negative) |

## Gaps

- The team dialog holds an `_autoBattleCheckbox` (`AutoBattleCheckboxContext`), but no view shows it for Classic Arena. Auto is set on the battle screen. The game remembers the last mode (`ClientBattleViewContext.IsInitialBattleModeAuto()`), and the probed fight started on Auto.
- Opening the arena from another screen: `AppViewModel.Routing.Open(ViewKey.ArenaDialog, null)` (Routing is static on AppViewModel). Tested from the Bastion.

# Clan Boss screens: findings

Probed live on build 11.95.0 (2026-11-29), for Fight Clan Boss.

| Screen | Context | What matters |
|---|---|---|
| Clan Boss list | `AllianceEnemies.Dialog.AllianceEnemiesDialogContext` | Open with `Routing.Open(ViewKey.AllianceBossesDialog, state)`, where `state` is `AllianceEnemiesDialogContext+State` with `Type = AllianceEnemyType.AllianceBoss`. With a null state the dialog opens empty. |
| | `AllianceEnemies.Battles.AllianceEnemiesBattlesContext` | `_enemies` holds every difficulty, including ones scrolled out of view; `_canStart`, `_startButtonEnabled`, `OnStartClick()` |
| | `AllianceEnemies.EnemyItem.AllianceEnemyItemContext` | `_id` = AllianceBossTypeId (Easy 0 … UltraNightmare 5), `_unlocked`, `OnClick()` selects it |
| Team selection | `HeroesSelectionDialog.HeroesSelectionAllianceBossDialogContext` | Opens with the last team. `_quickBattleCheckbox` (`AllianceBossQuickBattleCheckboxContext`): `Active`, `_locked`, `OnToggleClicked()`. `StartBattleClick()` |
| Quick battle result | `ECS.ViewModel.QuickBattle.QuickBattleFinishAllianceBossOverlayContext` | `SendBattleFinishResultInstantly` is true (the result is already sent), `_resultIsReady`, `IsClosingAllowed`, `Damage`. `Close()` returns to team selection. |

## Gaps

- `Bosses.MaxUnlockedId` and `Bosses.MaxQuickBattleBossAvailable` (`Nullable<AllianceBossTypeId>`) both read as Easy through the interop, whatever they hold (the raw `value` field reads garbage). The list entries are the reliable source.
- Clan Boss keys: `Account.ResourceCount(ResourceTypeId.AllianceBossKey = 300)`.

## Campaign screens: findings (build 11.95)

- Team selection for a stage opens with `Routing.Open(ViewKey.HeroesSelectionDialogToStory, HeroesSelectionPveDialogContext.State { StageId })`, the same way a quest's Go button opens it. The last team used is already in place, and `StartBattleClick()` starts the battle.
- A stage's id comes from `StaticStageData.BuildStageId(AreaTypeId.Story, RegionTypeId, DifficultyId, number)`. This method is **static**, which `Il2CppReflection.Call` does not look for. `StaticStageData.StageIds(region, difficulty)` throws "Collection was modified" when it is enumerated.
- The player's results are on `UserWrapper.Stages`: `IsPassed(stageId)` and `GetStars(stageId)`.
- The result screen is `BattleFinishStorylineDialogContext`. `OnQuickRestartPressed()` replays the stage, and `Close()` returns to the Campaign map.
- A stage that drops a champion the player collects (Hard 9-7, Spiritwalker) opens `HeroTypeInfoOverlayContext` after the battle, on top of the result screen. Until its `Close()` is called, the result screen doesn't show.
- A Daily quest's progress is `QuestState.Completions[i].Periodic.CurrentPoints`. It can read 0 even when the quest is already Completed.

## Champion level-up: findings (build 11.95)

- `LevelUpHeroCmd(int heroId, Il2CppStructArray<int> heroMaterialIds, Il2CppStructArray<BlackMarketItemId> bmiMaterialIds, bool isFastFeeding, bool deactivateArtifacts)` feeds the material champions to the hero, as the Tavern does. The second array holds XP brews and must be of the game's `BlackMarketItemId` type, even when it is empty. IL2CPP arrays are made on the main thread.
- Champions are `UserWrapper.Heroes.GetInventoryHeroes()` (Hero: `Grade`, `Level`, `Locked`, `InInventory`, `InStorage`, `InBathhouse`, `Marker`, `Type.Rarity`). `PresetsWithHero(id)` lists a champion's team presets, and `Heroes.ArtifactData.ArtifactDataByHeroId[id].ArtifactIdByKind` lists what it wears.
- The LevelUpHero Daily quest counts levels gained. One 1★ level-1 food champion fed to a 1★ level-1 champion completed a quest that needed 3.

## Portal summons: findings (build 11.95)

- Issuing `OpenShardsCmd(ShardTypeId.Mystery, 1)` directly is rejected by the game server, every time.
- The Portal works: `Routing.Open(ViewKey.PortalDialog)` opens `PortalDialogContext` on its Summon tab (`Current` is Summon). On `_summonTab` (SummonTabContext), `SelectShardTypeId(1)` selects Mystery shards, which `_selectedShardTypeId` confirms, and `SingleSummon()` summons one.
- A summon is done once the shard count has gone down and the Portal's `_uiBlocked` is false again. `PortalDialogContext.Close()` leaves the Portal.

## Market slots after a purchase: findings (build 11.95)

- A bought item moves from `UserMagicShopData.Items` to `PurchasedItems` but keeps its slot. Item ids follow slot order (0 to 11). Counting `Items` alone after a purchase shifts a locked-slot item into the unlocked range, and the game server then rejects `BuyMagicShopItemCmd` for it. Raider counts the slots over both lists, in id order.
- A rejected command gives no reason in its `IfError` callback. The overloads are `IfError(Action)` and `IfError(Action<INotifyingCmd>)`; the second hands over the command, not an exception. Raider reads the reason from the command's `Response` error fields and from the message box Raid shows.

## Dungeon stages: findings (build 11.95)

- A Dungeon's normal stages have `DifficultyId.None` (9), not Normal. Their id is 2 + region + 9 + stage number, for example 2069001 for Dragon's Lair stage 1 and 2019001 for Void Keep stage 1. Ids built with `DifficultyId.Normal` don't exist. Hard stages (2062001 and on) exist for some Dungeons.
- Team selection is `ViewKey.HeroesSelectionDialogToDungeons`, with the same `HeroesSelectionPveDialogContext.State { StageId }` as the Campaign. The result screen is `BattleFinishDungeonDialogContext`, which has `OnQuickRestartPressed()`, like the Campaign's.

## Market refresh: findings (build 11.95)

- The Market's items change on a timer (`StaticMagicShopData.Settings.RefreshSec`). The client keeps showing the last items until it sends the free timed refresh, `RefreshMagicShopPrizesV2Cmd(RefreshPossibleRewardsRequestDto { IsFree = true })`, which opening the Market screen does. `MagicShop.IsFreeRefreshAvailable()` says whether it is due.
- Buying an item from a stale list gets "Error: This item is no longer available." This was seen live with `LastRefreshTime` 16:25, read hours later.
- Raider sends only that free refresh, only when it is due, and never a paid one.
