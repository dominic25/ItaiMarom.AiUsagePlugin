using ItaiMarom.AiUsagePlugin;
using ItaiMarom.AiUsagePlugin.Widgets;
using MacroDeck.Plugin.Testing;
using MacroDeck.Sdk;
using MacroDeck.Sdk.Widgets;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace ItaiMarom.AiUsagePlugin.Tests;

/// <summary>
/// Behaviour tests through <see cref="PluginTestHarness" />: the plugin's own capability handlers run,
/// but nothing crosses a socket.
/// </summary>
[TestFixture]
public sealed class PluginIntegrationTests
{
	internal static PluginTestHarness CreateHarness()
	{
		return PluginTestHarness.Create(builder => Composition.Register(
			builder.UseLocalization(Strings.LocalizationCatalog)));
	}

	internal static async Task<(PluginTestHarness Harness, PluginIntegration Integration)> CreateInitializedAsync()
	{
		var harness = CreateHarness();
		await harness.InitializeIntegrationsAsync();
		var integration = harness.Services.GetServices<IPluginIntegration>().OfType<PluginIntegration>().Single();
		await ((IWidgetTypeProvider)integration).InitializeAsync(harness.Context.WidgetTypes);
		return (harness, integration);
	}

	[Test]
	public async Task The_plugin_builds_and_initializes()
	{
		await using var harness = CreateHarness();

		Assert.DoesNotThrowAsync(harness.InitializeIntegrationsAsync);
	}

	[Test]
	public async Task Both_widget_types_are_registered_with_clear_ai_usage_hub_names()
	{
		var (harness, _) = await CreateInitializedAsync();
		await using var _harness = harness;

		var expected = new Dictionary<string, string>(StringComparer.Ordinal)
		{
			[UsageTileWidget.TypeId] = "AI Usage Hub · Metric",
			[UsageBoardWidget.TypeId] = "AI Usage Hub · Overview"
		};
		Assert.That(harness.Context.WidgetTypes.WidgetTypes.Keys, Is.EquivalentTo(expected.Keys));
		foreach (var (id, name) in expected)
		{
			var descriptor = harness.Context.WidgetTypes.WidgetTypes[id];
			Assert.That(LocalizedTexts.Resolve(descriptor.Name), Is.EqualTo(name), id);
		}
	}

	[Test]
	public async Task The_default_short_press_action_of_both_widgets_is_refresh()
	{
		var (harness, _) = await CreateInitializedAsync();
		await using var _harness = harness;

		foreach (var id in new[] { UsageTileWidget.TypeId, UsageBoardWidget.TypeId })
		{
			var descriptor = harness.Context.WidgetTypes.WidgetTypes[id];
			Assert.That(descriptor.DefaultShortPressAction?.ActionId, Is.EqualTo(Actions.RefreshUsageAction.ActionId), id);
		}
	}
}

/// <summary>
/// The localization set is generated from <c>Localization/Strings.resx</c>, so these guard the wiring
/// rather than any wording: a missing catalog registration leaves every label showing its raw key.
/// </summary>
[TestFixture]
public sealed class LocalizationTests
{
	[Test]
	public void The_catalog_is_scoped_to_the_plugin_id()
	{
		Assert.That(Strings.LocalizationCatalog.Scope, Is.EqualTo("plugin:com.itaimarom.ai-usage-hub"));
	}

	[Test]
	public void English_is_the_default_culture()
	{
		Assert.That(Strings.LocalizationCatalog.DefaultCulture, Is.EqualTo("en"));
		Assert.That(Strings.LocalizationCatalog.Cultures, Does.Contain("en"));
	}

	[Test]
	public void Every_key_the_default_culture_declares_resolves_to_text()
	{
		var keys = Strings.LocalizationCatalog.KeysOf("en").ToList();
		Assert.That(keys, Is.Not.Empty);
		foreach (var key in keys)
		{
			Assert.That(Strings.LocalizationCatalog.TryGetTemplate("en", key, out var text), Is.True, key);
			Assert.That(text, Is.Not.Empty, key);
		}
	}
}
