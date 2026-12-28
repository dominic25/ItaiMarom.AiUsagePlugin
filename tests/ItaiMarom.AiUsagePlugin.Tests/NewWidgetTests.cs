using System.Text.Json;
using ItaiMarom.AiUsagePlugin.Domain;
using ItaiMarom.AiUsagePlugin.Services;
using ItaiMarom.AiUsagePlugin.Widgets;
using MacroDeck.Ui.Model.Nodes;
using MacroDeck.Ui.Model.Surfaces;
using MacroDeck.Ui.Runtime;
using NUnit.Framework;

namespace ItaiMarom.AiUsagePlugin.Tests;

[TestFixture]
public sealed class UsageMeterWidgetTests
{
	private static readonly Guid _connectionId = Guid.Parse("11111111-2222-3333-4444-555555555555");

	private static UiSurface WidgetSurface(object? data)
	{
		return new UiSurface
		{
			Kind = UiSurfaceKinds.Widget,
			SessionMode = UiSessionModes.Shared,
			Attributes = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
			{
				[UiWidgetSurfaceAttributes.WidgetType] = JsonSerializer.SerializeToElement("com.itaimarom.ai-usage-hub::usage-meter"),
				[UiWidgetSurfaceAttributes.Data] = JsonSerializer.SerializeToElement(data ?? new { })
			}
		};
	}

	private static UiSurface SampleSurface()
	{
		return new UiSurface
		{
			Kind = UiSurfaceKinds.Preview,
			SessionMode = UiSessionModes.Shared,
			Attributes = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
			{
				[UiWidgetSurfaceAttributes.WidgetType] = JsonSerializer.SerializeToElement("com.itaimarom.ai-usage-hub::usage-meter"),
				[UiWidgetSurfaceAttributes.Sample] = JsonSerializer.SerializeToElement(true),
				[UiWidgetSurfaceAttributes.Data] = JsonSerializer.SerializeToElement(new { })
			}
		};
	}

	private static object Data(string metric = "rolling") => new { connection = _connectionId.ToString("D"), metric };

	[Test]
	public void The_sample_preview_reads_nothing_live()
	{
		var surface = SampleSurface();
		var controller = UsageMeterWidget.BuildView(surface, _ => throw new InvalidOperationException("sample must not read snapshots"));
		using var view = new UiView(surface, controller.Root);

		Assert.Multiple(() =>
		{
			Assert.That(UiText.All(view.Tree.Root), Has.Some.EqualTo("42%"));
			Assert.That(UiText.All(view.Tree.Root), Has.Some.EqualTo("Resets 17:00"));
			Assert.That(UiNodeFind.ById(view.Tree.Root, "bar"), Is.Not.Null);
		});
	}

	[Test]
	public void A_percent_metric_shows_the_value_qualifier_bar_reset_and_no_ring()
	{
		var surface = WidgetSurface(Data());
		var resets = DateTimeOffset.UtcNow.AddHours(2).AddMinutes(15);
		var snapshot = Fixtures.Snapshot(_connectionId, ConnectionStatus.Ok, Fixtures.PercentMetric(percent: 30, resetsAt: resets));
		var controller = UsageMeterWidget.BuildView(surface, _ => snapshot);
		using var view = new UiView(surface, controller.Root);

		var texts = UiText.All(view.Tree.Root);
		var bar = UiNodeFind.ById(view.Tree.Root, "bar")!;
		Assert.Multiple(() =>
		{
			Assert.That(texts, Has.Some.EqualTo("30%"));
			Assert.That(texts, Has.Some.EqualTo("used"));
			Assert.That(texts, Has.Some.Contains("Resets in"));
			Assert.That(UiNodeFind.ById(view.Tree.Root, "gauge"), Is.Null, "the meter widget never draws a ring");
			Assert.That(UiNodeFind.ById(view.Tree.Root, "layout")?.Type, Is.EqualTo("ui.responsive"));
			Assert.That(UiNodeFind.ById(view.Tree.Root, "wide"), Is.Not.Null);
			Assert.That(bar.Properties["end"].GetDouble(), Is.EqualTo(0.3));
		});
	}

	[Test]
	public void An_amount_without_a_limit_has_no_bar_and_an_error_shows_no_old_number()
	{
		var surface = WidgetSurface(Data("balance"));
		ConnectionSnapshot current = Fixtures.Snapshot(
			_connectionId,
			ConnectionStatus.Ok,
			Fixtures.AmountMetric("balance", 12.5m, null, direction: MetricDirection.Remaining));
		var controller = UsageMeterWidget.BuildView(surface, _ => current);
		using var view = new UiView(surface, controller.Root);
		Assert.That(UiNodeFind.ById(view.Tree.Root, "bar"), Is.Null);
		Assert.That(UiText.All(view.Tree.Root), Has.Some.EqualTo("12.5 USD"));

		current = new ConnectionSnapshot
		{
			ConnectionId = _connectionId,
			ProviderId = "opencode-go",
			ConnectionName = "OpenCode Go",
			Status = ConnectionStatus.Error,
			Failure = FailureCategory.Authentication,
			FailureMessage = "HTTP 401",
			AttemptedAt = DateTimeOffset.UtcNow
		};
		controller.Update();
		Assert.Multiple(() =>
		{
			Assert.That(UiText.All(view.Tree.Root), Has.Some.EqualTo("Sign-in failed"));
			Assert.That(UiText.All(view.Tree.Root), Has.None.EqualTo("12.5 USD"));
			Assert.That(UiText.All(view.Tree.Root), Has.Some.EqualTo("Error"));
			Assert.That(UiNodeFind.ById(view.Tree.Root, "bar"), Is.Null);
		});
	}

	[Test]
	public void Stale_and_limit_states_use_data_colours()
	{
		var surface = WidgetSurface(new { connection = _connectionId.ToString("D"), metric = "rolling", accentColor = "#112233" });
		ConnectionSnapshot current = Fixtures.Snapshot(_connectionId, ConnectionStatus.Stale, Fixtures.PercentMetric(percent: 30)) with
		{
			Failure = FailureCategory.Network,
			FetchedAt = DateTimeOffset.UtcNow.AddMinutes(-5)
		};
		var controller = UsageMeterWidget.BuildView(surface, _ => current);
		using var view = new UiView(surface, controller.Root);
		Assert.That(UiNodeFind.ById(view.Tree.Root, "bar")!.Properties["endColor"].GetString(), Is.EqualTo("#f59e0b"));
		Assert.That(UiText.All(view.Tree.Root), Has.Some.EqualTo("Stale"));
		Assert.That(UiText.All(view.Tree.Root), Has.Some.Contains("Last updated"));

		current = Fixtures.Snapshot(_connectionId, ConnectionStatus.Ok, Fixtures.PercentMetric(percent: 100, reached: true));
		controller.Update();
		Assert.Multiple(() =>
		{
			Assert.That(UiNodeFind.ById(view.Tree.Root, "bar")!.Properties["endColor"].GetString(), Is.EqualTo("#ef4444"));
			Assert.That(UiNodeFind.ById(view.Tree.Root, "value")!.Properties["color"].GetString(), Is.EqualTo("#ef4444"));
			Assert.That(UiText.All(view.Tree.Root), Has.Some.EqualTo("Limit reached"));
		});
	}

	[Test]
	public void The_meter_configuration_offers_connection_metric_pickers_and_appearance()
	{
		var connections = new List<ProviderConnection> { Fixtures.OpenCode(_connectionId, "My Go") };
		var surface = new UiSurface
		{
			Kind = UiSurfaceKinds.Config,
			SessionMode = UiSessionModes.Exclusive,
			Attributes = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
			{
				[UiConfigSurfaceAttributes.EntryPoint] = JsonSerializer.SerializeToElement("widget-config"),
				[UiConfigSurfaceAttributes.WidgetType] = JsonSerializer.SerializeToElement("com.itaimarom.ai-usage-hub::usage-meter"),
				[UiConfigSurfaceAttributes.WidgetData] = JsonSerializer.SerializeToElement(new { connection = _connectionId.ToString("D"), metric = "rolling" })
			}
		};

		using var view = new UiView(surface, UsageMeterWidget.BuildConfiguration(surface, connections));

		Assert.Multiple(() =>
		{
			Assert.That(UiNodeFind.ById(view.Tree.Root, "connection"), Is.Not.Null);
			Assert.That(UiNodeFind.ById(view.Tree.Root, "metric"), Is.Not.Null);
			Assert.That(UiNodeFind.ById(view.Tree.Root, "accentColor"), Is.Not.Null);
			Assert.That(UiNodeFind.ById(view.Tree.Root, "flows"), Is.Not.Null);
		});
	}
}

[TestFixture]
public sealed class UsageGaugesWidgetTests
{
	private static readonly Guid _a = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
	private static readonly Guid _b = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002");

	private static UiSurface WidgetSurface(object? data)
	{
		return new UiSurface
		{
			Kind = UiSurfaceKinds.Widget,
			SessionMode = UiSessionModes.Shared,
			Attributes = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
			{
				[UiWidgetSurfaceAttributes.WidgetType] = JsonSerializer.SerializeToElement("com.itaimarom.ai-usage-hub::usage-gauges"),
				[UiWidgetSurfaceAttributes.Data] = JsonSerializer.SerializeToElement(data ?? new { })
			}
		};
	}

	private static UiSurface SampleSurface()
	{
		return new UiSurface
		{
			Kind = UiSurfaceKinds.Preview,
			SessionMode = UiSessionModes.Shared,
			Attributes = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
			{
				[UiWidgetSurfaceAttributes.WidgetType] = JsonSerializer.SerializeToElement("com.itaimarom.ai-usage-hub::usage-gauges"),
				[UiWidgetSurfaceAttributes.Sample] = JsonSerializer.SerializeToElement(true),
				[UiWidgetSurfaceAttributes.Data] = JsonSerializer.SerializeToElement(new { })
			}
		};
	}

	[Test]
	public void The_sample_preview_reads_nothing_live_and_shows_four_rings()
	{
		var surface = SampleSurface();
		var controller = UsageGaugesWidget.BuildView(surface, _ => throw new InvalidOperationException("sample must not read snapshots"));
		using var view = new UiView(surface, controller.Root);

		var texts = UiText.All(view.Tree.Root);
		Assert.Multiple(() =>
		{
			Assert.That(texts, Has.Some.EqualTo("42%"));
			Assert.That(texts, Has.Some.EqualTo("Sample: rolling limit"));
			Assert.That(texts, Has.Some.EqualTo("Sample: credits"));
			Assert.That(texts, Has.None.EqualTo("Selected total (computed)"));
			Assert.That(UiNodeFind.ById(view.Tree.Root, "gauge-0"), Is.Not.Null);
			Assert.That(UiNodeFind.ById(view.Tree.Root, "gauge-3"), Is.Not.Null);
			Assert.That(UiNodeFind.ById(view.Tree.Root, "grid-row-1"), Is.Not.Null);
		});
	}

	[Test]
	public void An_empty_gauges_widget_shows_onboarding_text()
	{
		var surface = WidgetSurface(new { });
		var controller = UsageGaugesWidget.BuildView(surface, _ => null);
		using var view = new UiView(surface, controller.Root);

		Assert.That(UiText.All(view.Tree.Root), Has.Some.EqualTo("No gauges yet. Add up to four in the widget settings."));
	}

	[Test]
	public void Configured_gauges_map_their_metrics_and_only_draw_rings_when_a_percentage_exists()
	{
		var surface = WidgetSurface(new
		{
			row1Connection = _a.ToString("D"),
			row1Metric = "rolling",
			row2Connection = _b.ToString("D"),
			row2Metric = "balance"
		});
		var resetsAt = DateTimeOffset.UtcNow.AddHours(1).AddMinutes(30);
		var snapshots = new Dictionary<Guid, ConnectionSnapshot>
		{
			[_a] = Fixtures.Snapshot(_a, ConnectionStatus.Ok, Fixtures.PercentMetric("rolling", "Rolling limit", percent: 30, resetsAt: resetsAt)) with { ConnectionName = "Account A" },
			[_b] = Fixtures.Snapshot(_b, ConnectionStatus.Ok, Fixtures.AmountMetric("balance", 12.5m, null, direction: MetricDirection.Remaining)) with { ConnectionName = "Account B" }
		};
		var controller = UsageGaugesWidget.BuildView(surface, id => snapshots.GetValueOrDefault(id));
		using var view = new UiView(surface, controller.Root);

		var texts = UiText.All(view.Tree.Root);
		Assert.Multiple(() =>
		{
			Assert.That(texts, Has.Some.EqualTo("30%"));
			Assert.That(texts, Has.Some.EqualTo("Rolling limit"));
			Assert.That(texts, Has.Some.EqualTo("12.5 USD"));
			Assert.That(UiNodeFind.ById(view.Tree.Root, "gauge-0"), Is.Not.Null);
			Assert.That(UiNodeFind.ById(view.Tree.Root, "gauge-1"), Is.Null, "no ring for an amount without a percentage");
			Assert.That(UiNodeFind.ById(view.Tree.Root, "gauge-0")!.Properties["level"].GetDouble(), Is.EqualTo(0.3));
			Assert.That(UiNodeFind.ById(view.Tree.Root, "cell-1"), Is.Not.Null);
		});
	}

	[Test]
	public void Gauge_error_states_show_the_failure_and_stale_gauges_keep_the_marker()
	{
		var surface = WidgetSurface(new
		{
			row1Connection = _a.ToString("D"),
			row1Metric = "rolling",
			row2Connection = _b.ToString("D"),
			row2Metric = "rolling"
		});
		var snapshots = new Dictionary<Guid, ConnectionSnapshot>
		{
			[_a] = Fixtures.Snapshot(_a, ConnectionStatus.Stale, Fixtures.PercentMetric("rolling", "Rolling limit", percent: 88)) with
			{
				ConnectionName = "Account A",
				Failure = FailureCategory.Network,
				FetchedAt = DateTimeOffset.UtcNow.AddMinutes(-5)
			},
			[_b] = new ConnectionSnapshot
			{
				ConnectionId = _b,
				ProviderId = "opencode-go",
				ConnectionName = "Account B",
				Status = ConnectionStatus.Error,
				Failure = FailureCategory.Entitlement,
				FailureMessage = "HTTP 403",
				AttemptedAt = DateTimeOffset.UtcNow
			}
		};
		var controller = UsageGaugesWidget.BuildView(surface, id => snapshots.GetValueOrDefault(id));
		using var view = new UiView(surface, controller.Root);

		var texts = UiText.All(view.Tree.Root);
		Assert.Multiple(() =>
		{
			Assert.That(texts, Has.Some.EqualTo("88%"));
			Assert.That(texts, Has.Some.Contains("Stale"));
			Assert.That(texts, Has.Some.EqualTo("Not entitled"));
			Assert.That(texts, Has.Some.EqualTo("HTTP 403"));
			Assert.That(UiNodeFind.ById(view.Tree.Root, "gauge-0")!.Properties["levelColor"].GetString(), Is.EqualTo("#f59e0b"));
			Assert.That(UiNodeFind.ById(view.Tree.Root, "gauge-1"), Is.Null, "an error gauge never shows an old number or ring");
		});
	}

	[Test]
	public void The_gauges_configuration_has_four_pickers_and_appearance()
	{
		var connections = new List<ProviderConnection> { Fixtures.OpenCode(_a, "My Go") };
		var surface = new UiSurface
		{
			Kind = UiSurfaceKinds.Config,
			SessionMode = UiSessionModes.Exclusive,
			Attributes = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
			{
				[UiConfigSurfaceAttributes.EntryPoint] = JsonSerializer.SerializeToElement("widget-config"),
				[UiConfigSurfaceAttributes.WidgetType] = JsonSerializer.SerializeToElement("com.itaimarom.ai-usage-hub::usage-gauges"),
				[UiConfigSurfaceAttributes.WidgetData] = JsonSerializer.SerializeToElement(new { row1Connection = _a.ToString("D"), row1Metric = "rolling" })
			}
		};

		using var view = new UiView(surface, UsageGaugesWidget.BuildConfiguration(surface, connections));

		Assert.Multiple(() =>
		{
			for (var row = 1; row <= UsageGaugesWidget.MaxItems; row++)
			{
				Assert.That(UiNodeFind.ById(view.Tree.Root, UsageGaugesWidget.ConnectionKey(row)), Is.Not.Null);
				Assert.That(UiNodeFind.ById(view.Tree.Root, UsageGaugesWidget.MetricKey(row)), Is.Not.Null);
			}

			Assert.That(UiNodeFind.ById(view.Tree.Root, "accentColor"), Is.Not.Null);
			Assert.That(UiNodeFind.ById(view.Tree.Root, "flows"), Is.Not.Null);
		});
	}
}
