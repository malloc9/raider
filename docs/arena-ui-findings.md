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
