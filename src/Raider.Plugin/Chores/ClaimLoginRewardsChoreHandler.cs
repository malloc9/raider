namespace Raider.Plugin.Chores;

using static Raider.Plugin.Chores.ClaimChore;
using static Raider.Plugin.Game.Il2CppReflection;

/// <summary>
/// Claim login rewards: takes the gifts the game hands out for logging in, when they are ready: today's Monthly
/// loyalty reward and the Advent calendar's open days.
/// <para>
/// Game side:
/// <list type="bullet">
/// <item>Monthly loyalty: <c>UserWrapper.MonthlyLoyaltyProgram</c>; <c>IsProgramEnded()</c> and
/// <c>HasRewardToCollectByCurrentDay()</c> say whether today's reward is waiting;
/// <c>CollectMonthlyLoyaltyProgramRewardCmd()</c> takes it.</item>
/// <item>Advent calendar: <c>UserWrapper.AdventCalendar</c>; <c>IsEnabled()</c>, then per calendar
/// (<c>AdventCalendarTypeId</c>) <c>AnyRewardAvailable(type)</c>, the game's own
/// <c>AssertCanCollectAllAvailableDailyRewards(type)</c> and <c>AllAvailableSlots(type)</c>;
/// <c>CollectAvailableAdventCalendarDailyRewardsCmd(type, slotIndexes)</c> takes them all, as the calendar's own
/// "collect all" does.</item>
/// </list>
/// </para>
/// </summary>
internal sealed class ClaimLoginRewardsChoreHandler : IChoreHandler
{
    private const string LoyaltyCommand = "Client.Model.Gameplay.DailyRewards.Commands.CollectMonthlyLoyaltyProgramRewardCmd";
    private const string AdventCommand = "Client.Model.Gameplay.AdventCalendar.Commands.CollectAvailableAdventCalendarDailyRewardsCmd";
    private const string AdventCalendarTypeIdName = "SharedModel.Meta.AdventCalendar.Data.AdventCalendarTypeId";

    /// <summary>The game's calendars (AdventCalendarTypeId without None).</summary>
    private static readonly string[] Calendars = { "Daily25", "Second", "Third", "Fourth" };

    private static readonly ClaimSource[] Sources =
    {
        new("Monthly loyalty", MonthlyLoyalty),
        new("Advent calendar", AdventCalendar),
    };

    public Task<ChoreHandlerResult> ExecuteAsync(Dictionary<string, object>? parameters) =>
        ClaimChore.ExecuteAsync("Claim login rewards", parameters, Sources);

    private static SourceFinding MonthlyLoyalty(object user)
    {
        var loyalty = GetRequired(user, "MonthlyLoyaltyProgram");
        if (Ask(loyalty, "IsProgramEnded"))
        {
            return SourceFinding.Nothing("ProgramEnded");
        }

        if (!LoyaltyReady(user))
        {
            return SourceFinding.Nothing("AlreadyCollectedToday");
        }

        var day = Convert.ToInt32(Call(loyalty, "CurrentDayNumber"));
        return SourceFinding.Ready(new[]
        {
            new Claim(LoyaltyCommand, Array.Empty<object?>(), new { day },
                Recheck(LoyaltyReady, "today's loyalty reward is no longer waiting"))
        });
    }

    private static bool LoyaltyReady(object user) =>
        Ask(GetRequired(user, "MonthlyLoyaltyProgram"), "HasRewardToCollectByCurrentDay");

    private static SourceFinding AdventCalendar(object user)
    {
        var advent = GetRequired(user, "AdventCalendar");
        if (!Ask(advent, "IsEnabled"))
        {
            return SourceFinding.Nothing("NoAdventCalendar");
        }

        var claims = new List<Claim>();
        foreach (var calendar in Calendars)
        {
            var type = GameEnum(AdventCalendarTypeIdName, calendar);
            if (!AdventReady(user, type))
            {
                continue;
            }

            var slots = Items(Call(advent, "AllAvailableSlots", type))
                .Select(slot => Convert.ToInt32(Get(slot, "SlotIndex")))
                .ToList()
                .Distinct()
                .ToList();
            if (slots.Count == 0)
            {
                continue;
            }

            claims.Add(new Claim(AdventCommand, new[] { type, Il2CppIntList(slots) }, new { calendar, slots },
                Recheck(u => AdventReady(u, type), $"the {calendar} calendar has nothing left to collect")));
        }

        return SourceFinding.Ready(claims);
    }

    private static bool AdventReady(object user, object type)
    {
        var advent = GetRequired(user, "AdventCalendar");
        return Ask(advent, "AnyRewardAvailable", type)
               && GameAllows(() => Call(advent, "AssertCanCollectAllAvailableDailyRewards", type));
    }
}
