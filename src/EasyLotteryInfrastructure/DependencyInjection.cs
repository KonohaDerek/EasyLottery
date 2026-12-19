using EasyLotteryApplication.DonateActivities;
using EasyLotteryApplication.Payments;
using EasyLotteryApplication.Settings;
using EasyLotteryApplication.Templates;
using EasyLotteryApplication.ObsAssets;
using EasyLotteryApplication.Interactions;
using EasyLotteryInfrastructure.DonateActivities;
using EasyLotteryInfrastructure.Payments;
using EasyLotteryInfrastructure.Settings;
using EasyLotteryInfrastructure.Storage;
using EasyLotteryInfrastructure.Templates;
using EasyLotteryInfrastructure.ObsAssets;
using EasyLotteryInfrastructure.Interactions;
using EasyLotteryInfrastructure.Shop;
using EasyLotteryDomain.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace EasyLotteryInfrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddEasyLotteryInfrastructure(this IServiceCollection services)
    {
        services.AddOptions<StorageProviderOptions>()
            .BindConfiguration(StorageProviderOptions.SectionName)
            .Validate(options => { options.Validate(); options.ValidateAdapterAvailability(); return true; }, "Storage provider 設定無效")
            .ValidateOnStart();
        services.AddHostedService<SqliteSchemaMigrator>();
        services.AddSingleton<IStorageGateProvider, StorageGateProvider>();
        services.AddSingleton<SqliteHubLinkRepository>(sp =>
            new SqliteHubLinkRepository(sp.GetRequiredService<IOptions<StorageProviderOptions>>().Value));
        services.AddSingleton<YamlDonateActivityEventStore>();
        services.AddSingleton<IDonateActivityEventStore>(sp => sp.GetRequiredService<YamlDonateActivityEventStore>());
        services.AddSingleton<YamlDonateActivityRepository>();
        services.AddSingleton<SqliteDonateActivityRepository>();
        services.AddSingleton<IDonateLotteryActivityRepository>(sp =>
        {
            var provider = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<StorageProviderOptions>>().Value.NormalizedProvider;
            return provider == "sqlite"
                ? sp.GetRequiredService<SqliteDonateActivityRepository>()
                : sp.GetRequiredService<YamlDonateActivityRepository>();
        });
        services.AddSingleton<JsonPaymentEventRepository>();
        services.AddSingleton<SqlitePaymentEventRepository>();
        services.AddSingleton<IPaymentEventRepository>(sp =>
        {
            var provider = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<StorageProviderOptions>>().Value.NormalizedProvider;
            return provider == "sqlite"
                ? sp.GetRequiredService<SqlitePaymentEventRepository>()
                : sp.GetRequiredService<JsonPaymentEventRepository>();
        });
        services.AddSingleton<JsonPaymentOrderRepository>();
        services.AddSingleton<SqlitePaymentOrderRepository>();
        services.AddSingleton<IPaymentOrderRepository>(sp =>
        {
            var provider = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<StorageProviderOptions>>().Value.NormalizedProvider;
            return provider == "sqlite"
                ? sp.GetRequiredService<SqlitePaymentOrderRepository>()
                : sp.GetRequiredService<JsonPaymentOrderRepository>();
        });
        services.AddSingleton<JsonOvertimeFeedRepository>();
        services.AddSingleton<SqliteOvertimeFeedRepository>();
        services.AddSingleton<IOvertimeFeedRepository>(sp =>
        {
            var provider = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<StorageProviderOptions>>().Value.NormalizedProvider;
            return provider == "sqlite"
                ? sp.GetRequiredService<SqliteOvertimeFeedRepository>()
                : sp.GetRequiredService<JsonOvertimeFeedRepository>();
        });
        services.AddSingleton<IOvertimeFeedMutationRepository>(sp =>
        {
            var provider = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<StorageProviderOptions>>().Value.NormalizedProvider;
            return provider == "sqlite"
                ? sp.GetRequiredService<SqliteOvertimeFeedRepository>()
                : sp.GetRequiredService<JsonOvertimeFeedRepository>();
        });
        services.AddSingleton<YamlSettingsDocumentRepository>();
        services.AddSingleton<ISettingsYamlDocumentRepository>(sp => sp.GetRequiredService<YamlSettingsDocumentRepository>());
        services.AddSingleton<YamlActivitiesDocumentRepository>();
        services.AddSingleton<IActivitiesYamlDocumentRepository>(sp => sp.GetRequiredService<YamlActivitiesDocumentRepository>());
        services.AddSingleton<YamlActivityResultsDocumentRepository>();
        services.AddSingleton<CoreLotteryDrawHistoryRepository>();
        services.AddSingleton<YamlCoreLotteryStageDocumentRepository>();
        services.AddSingleton<CoreLotteryStageRepository>();
        services.AddSingleton<IActivityResultsYamlDocumentRepository>(sp => sp.GetRequiredService<YamlActivityResultsDocumentRepository>());
        services.AddSingleton<YamlInteractionsDocumentRepository>();
        services.AddSingleton<SqliteInteractionsDocumentRepository>();
        services.AddSingleton<YamlInteractionRepository>();
        services.AddSingleton<SqliteInteractionRepository>();
        services.AddSingleton<IInteractionRepository>(sp =>
            sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<StorageProviderOptions>>().Value.NormalizedProvider == "sqlite"
                ? sp.GetRequiredService<SqliteInteractionRepository>()
                : sp.GetRequiredService<YamlInteractionRepository>());
        services.AddSingleton<IInteractionsYamlDocumentRepository>(sp =>
            sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<StorageProviderOptions>>().Value.NormalizedProvider == "sqlite"
                ? sp.GetRequiredService<SqliteInteractionsDocumentRepository>()
                : sp.GetRequiredService<YamlInteractionsDocumentRepository>());
        services.AddSingleton<ConfigSecretRedactor>();
        services.AddSingleton<SettingsSectionRules>();
        services.AddSingleton<YamlSettingsSectionRepository>();
        services.AddSingleton<SqliteSettingsSectionRepository>();
        services.AddSingleton<ISettingsSectionRepository>(sp =>
        {
            var provider = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<StorageProviderOptions>>().Value.NormalizedProvider;
            return provider == "sqlite"
                ? sp.GetRequiredService<SqliteSettingsSectionRepository>()
                : sp.GetRequiredService<YamlSettingsSectionRepository>();
        });
        services.AddSingleton<SettingsFileStore>();
        services.AddSingleton<SqliteConfigStore>();
        services.AddSingleton<SqliteConfigRepository>();
        services.AddSingleton<IEasyLotteryConfigRepository>(sp =>
        {
            var provider = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<StorageProviderOptions>>().Value.NormalizedProvider;
            return provider == "sqlite"
                ? sp.GetRequiredService<SqliteConfigRepository>()
                : sp.GetRequiredService<SettingsFileStore>();
        });
        services.AddSingleton<IEasyLotteryConfigStore>(sp =>
        {
            var provider = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<StorageProviderOptions>>().Value.NormalizedProvider;
            return provider == "sqlite"
                ? sp.GetRequiredService<SqliteConfigStore>()
                : sp.GetRequiredService<SettingsFileStore>();
        });
        services.AddSingleton<ActivityResultService>();
        services.AddSingleton<IPokeTemplateRepository, PokeTemplateRepository>();
        services.AddSingleton<IRouletteTemplateRepository, RouletteTemplateRepository>();
        services.AddSingleton<IActivityResultRepository, ActivityResultRepository>();
        services.AddSingleton<YamlObsAssetRepository>();
        services.AddSingleton<SqliteObsAssetRepository>();
        services.AddSingleton<IObsAssetRepository>(sp =>
        {
            var provider = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<StorageProviderOptions>>().Value.NormalizedProvider;
            return provider == "sqlite"
                ? sp.GetRequiredService<SqliteObsAssetRepository>()
                : sp.GetRequiredService<YamlObsAssetRepository>();
        });
        return services;
    }
}
