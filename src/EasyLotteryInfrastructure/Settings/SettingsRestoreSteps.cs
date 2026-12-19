namespace EasyLotteryInfrastructure.Settings;

/// <summary>The steps of a settings backup restore, in order; the live storage changes only between Staged and Replaced.</summary>
internal static class SettingsRestoreSteps
{
    public const string AttemptsRead = "attempts-read";
    public const string Staged = "staged";
    public const string Replaced = "replaced";
}
