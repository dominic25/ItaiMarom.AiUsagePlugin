using System.Text.Json;
using ItaiMarom.AiUsagePlugin.Domain;
using ItaiMarom.AiUsagePlugin.Services;
using ItaiMarom.AiUsagePlugin.Widgets;
using MacroDeck.Localization;
using MacroDeck.Ui.Model.Nodes;
using MacroDeck.Ui.Model.Surfaces;
using MacroDeck.Ui.Runtime;
using NUnit.Framework;

namespace ItaiMarom.AiUsagePlugin.Tests;

[TestFixture]
public sealed class UsageTileWidgetTests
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
				[UiWidgetSurfaceAttributes.WidgetType] = JsonSerializer.SerializeToElement("com.itaimarom.ai-usage-hub::usage-tile"),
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
				[UiWidgetSurfaceAttributes.WidgetType] = JsonSerializer.SerializeToElement("com.itaimarom.ai-usage-hub::usage-tile"),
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
		var controller = UsageTileWidget.BuildView(surface, _ => throw new InvalidOperationException("sample must not read snapshots"));
		using var view = new UiView(surface, controller.Root);

		Assert.That(UiText.All(view.Tree.Root), Has.Some.Contains("42%"));
		Assert.That(UiText.All(view.Tree.Root), Has.Some.Contains("Sample"));
	}

	[Test]
	public void An_unconfigured_tile_explains_what_to_choose()
	{
		var surface = WidgetSurface(new { });
		var controller = UsageTileWidget.BuildView(surface, _ => null);
		using var view = new UiView(surface, controller.Root);

		Assert.That(UiText.All(view.Tree.Root), Has.Some.EqualTo("Not configured"));
		Assert.That(UiText.All(view.Tree.Root), Has.Some.Contains("Choose a connection"));
	}

	[Test]
	public void A_connection_waiting_for_its_first_fetch_shows_a_waiting_state()
	{
		var surface = WidgetSurface(Data());
		var snapshot = ConnectionSnapshot.NeverFetched(_connectionId, "opencode-go", "OpenCode Go");
		var controller = UsageTileWidget.BuildView(surface, _ => snapshot);
		using var view = new UiView(surface, controller.Root);

		Assert.That(UiText.All(view.Tree.Root), Has.Some.EqualTo("Waiting for the first update…"));
		Assert.That(UiNodeFind.ById(view.Tree.Root, "gauge"), Is.Null);
		Assert.That(UiNodeFind.ById(view.Tree.Root, "bar"), Is.Null);
	}

	[Test]
	public void A_percent_metric_shows_the_value_qualifier_bar_and_reset_time()
	{
		var surface = WidgetSurface(Data());
		var resets = new DateTimeOffset(2026, 11, 21, 15, 0, 0, TimeSpan.Zero);
		var snapshot = Fixtures.Snapshot(_connectionId, ConnectionStatus.Ok, Fixtures.PercentMetric(percent: 30, resetsAt: resets));
		var controller = UsageTileWidget.BuildView(surface, _ => snapshot);
		using var view = new UiView(surface, controller.Root);

		var texts = UiText.All(view.Tree.Root);
		Assert.Multiple(() =>
		{
			Assert.That(texts, Has.Some.EqualTo("Rolling limit"));
			Assert.That(texts, Has.Some.EqualTo("30%"));
			Assert.That(texts, Has.Some.EqualTo("used"));
			Assert.That(texts, Has.Some.Contains("Resets"));
			Assert.That(UiNodeFind.ById(view.Tree.Root, "gauge"), Is.Not.Null);
			Assert.That(UiNodeFind.ById(view.Tree.Root, "status"), Is.Null, "no status pill for healthy data");
			Assert.That(UiNodeFind.ById(view.Tree.Root, "layout")?.Type, Is.EqualTo("ui.responsive"));
		});
	}

	[Test]
	public void A_used_amount_with_a_limit_gets_a_derived_percentage_bar()
	{
		var surface = WidgetSurface(Data("spend"));
		var snapshot = Fixtures.Snapshot(_connectionId, ConnectionStatus.Ok, Fixtures.AmountMetric("spend", 25m, 100m));
		var controller = UsageTileWidget.BuildView(surface, _ => snapshot);
		using var view = new UiView(surface, controller.Root);

		var texts = UiText.All(view.Tree.Root);
		Assert.Multiple(() =>
		{
			Assert.That(texts, Has.Some.EqualTo("spend"));
			Assert.That(texts, Has.Some.EqualTo("25 USD"));
			Assert.That(texts, Has.Some.EqualTo("used of 100 USD"));
			Assert.That(UiNodeFind.ById(view.Tree.Root, "gauge"), Is.Not.Null);
		});
	}

	[Test]
	public void An_amount_without_a_limit_has_no_bar()
	{
		var surface = WidgetSurface(Data("balance"));
		var snapshot = Fixtures.Snapshot(_connectionId, ConnectionStatus.Ok, Fixtures.AmountMetric("balance", 12.5m, null, direction: MetricDirection.Remaining));
		var controller = UsageTileWidget.BuildView(surface, _ => snapshot);
		using var view = new UiView(surface, controller.Root);

		Assert.That(UiText.All(view.Tree.Root), Has.Some.EqualTo("remaining"));
		Assert.That(UiNodeFind.ById(view.Tree.Root, "gauge"), Is.Null, "no percentage was supplied or derivable");
		Assert.That(UiNodeFind.ById(view.Tree.Root, "bar"), Is.Null, "no range bar fallback is built without a percentage");
	}

	[Test]
	public void A_metric_missing_from_the_snapshot_reads_not_supplied()
	{
		var surface = WidgetSurface(Data("weekly"));
		var snapshot = Fixtures.Snapshot(_connectionId, ConnectionStatus.Ok, Fixtures.PercentMetric("rolling"));
		var controller = UsageTileWidget.BuildView(surface, _ => snapshot);
		using var view = new UiView(surface, controller.Root);

		Assert.That(UiText.All(view.Tree.Root), Has.Some.EqualTo("Not supplied"));
		Assert.That(UiNodeFind.ById(view.Tree.Root, "gauge"), Is.Null);
		Assert.That(UiNodeFind.ById(view.Tree.Root, "bar"), Is.Null);
	}

	[Test]
	public void A_reached_limit_shows_the_limit_reached_pill()
	{
		var surface = WidgetSurface(Data("weekly"));
		var snapshot = Fixtures.Snapshot(_connectionId, ConnectionStatus.Ok, Fixtures.PercentMetric("weekly", percent: 100, reached: true, status: "rate-limited"));
		var controller = UsageTileWidget.BuildView(surface, _ => snapshot);
		using var view = new UiView(surface, controller.Root);

		Assert.That(UiText.All(view.Tree.Root), Has.Some.EqualTo("Limit reached"));
	}

	[Test]
	public void A_stale_value_keeps_the_number_with_an_explicit_stale_marker_and_timestamp()
	{
		var surface = WidgetSurface(Data());
		var fetchedAt = DateTimeOffset.UtcNow.AddMinutes(-10);
		var snapshot = Fixtures.Snapshot(_connectionId, ConnectionStatus.Stale, Fixtures.PercentMetric(percent: 30)) with
		{
			FetchedAt = fetchedAt,
			Failure = FailureCategory.Network,
			FailureMessage = "timeout"
		};
		var controller = UsageTileWidget.BuildView(surface, _ => snapshot);
		using var view = new UiView(surface, controller.Root);

		var texts = UiText.All(view.Tree.Root);
		Assert.Multiple(() =>
		{
			Assert.That(texts, Has.Some.EqualTo("30%"));
			Assert.That(texts, Has.Some.EqualTo("Stale"));
			Assert.That(texts, Has.Some.Contains("Last updated"));
		});
	}

	[Test]
	public void An_error_state_shows_the_failure_and_no_old_number()
	{
		var surface = WidgetSurface(Data());
		var snapshot = new ConnectionSnapshot
		{
			ConnectionId = _connectionId,
			ProviderId = "opencode-go",
			ConnectionName = "OpenCode Go",
			Status = ConnectionStatus.Error,
			Failure = FailureCategory.Authentication,
			FailureMessage = "HTTP 401",
			AttemptedAt = DateTimeOffset.UtcNow
		};
		var controller = UsageTileWidget.BuildView(surface, _ => snapshot);
		using var view = new UiView(surface, controller.Root);

		var texts = UiText.All(view.Tree.Root);
		Assert.Multiple(() =>
		{
			Assert.That(texts, Has.Some.EqualTo("Sign-in failed"));
			Assert.That(texts, Has.Some.EqualTo("HTTP 401"));
			Assert.That(texts, Has.None.EqualTo("30%"));
			Assert.That(UiNodeFind.ById(view.Tree.Root, "gauge"), Is.Null);
			Assert.That(UiNodeFind.ById(view.Tree.Root, "bar"), Is.Null);
		});
	}

	[Test]
	public void The_view_updates_when_a_fresh_snapshot_replaces_the_waiting_one()
	{
		var surface = WidgetSurface(Data());
		ConnectionSnapshot current = ConnectionSnapshot.NeverFetched(_connectionId, "opencode-go", "OpenCode Go");
		var controller = UsageTileWidget.BuildView(surface, _ => current);
		using var view = new UiView(surface, controller.Root);
		Assert.That(UiText.All(view.Tree.Root), Has.Some.EqualTo("Waiting for the first update…"));

		current = Fixtures.Snapshot(_connectionId, ConnectionStatus.Ok, Fixtures.PercentMetric(percent: 61));
		controller.Update();

		Assert.That(UiText.All(view.Tree.Root), Has.Some.EqualTo("61%"));
		Assert.That(view.DrainPatches(), Is.Not.Empty);
	}

	[Test]
	public void The_tile_uses_safe_area_padding_theme_roles_and_no_literal_background_by_default()
	{
		var surface = WidgetSurface(Data());
		var controller = UsageTileWidget.BuildView(surface, _ => Fixtures.Snapshot(_connectionId, ConnectionStatus.Ok, Fixtures.PercentMetric(percent: 30)));
		using var view = new UiView(surface, controller.Root);

		var root = UiNodeFind.ById(view.Tree.Root, "root")!;
		var value = UiNodeFind.ById(view.Tree.Root, "value")!;
		var gauge = UiNodeFind.ById(view.Tree.Root, "gauge")!;
		Assert.Multiple(() =>
		{
			Assert.That(root.Properties.ContainsKey("padding"), Is.True);
			Assert.That(root.Properties.ContainsKey("background"), Is.False, "the reader's surface shows when no background was chosen");
			Assert.That(value.Properties["role"].GetString(), Is.EqualTo("primary"));
			Assert.That(value.Properties.ContainsKey("color"), Is.False, "normal values follow the theme text role");
			Assert.That(gauge.Properties.ContainsKey("levelColor"), Is.False, "no explicit colour lets the reader's accent paint the gauge");
			Assert.That(gauge.Properties["level"].GetDouble(), Is.EqualTo(0.3));
			Assert.That(UiNodeFind.ById(view.Tree.Root, "wide"), Is.Not.Null, "a wide layout variant is available");
		});
	}

	[Test]
	public void An_explicit_accent_and_background_are_used_for_normal_data()
	{
		var surface = WidgetSurface(new { connection = _connectionId.ToString("D"), metric = "rolling", accentColor = "#112233", backgroundColor = "#445566" });
		var controller = UsageTileWidget.BuildView(surface, _ => Fixtures.Snapshot(_connectionId, ConnectionStatus.Ok, Fixtures.PercentMetric(percent: 30)));
		using var view = new UiView(surface, controller.Root);

		var root = UiNodeFind.ById(view.Tree.Root, "root")!;
		var gauge = UiNodeFind.ById(view.Tree.Root, "gauge")!;
		Assert.Multiple(() =>
		{
			Assert.That(root.Properties["background"].GetString(), Is.EqualTo("#445566"));
			Assert.That(gauge.Properties["levelColor"].GetString(), Is.EqualTo("#112233"));
		});
	}

	[Test]
	public void Stale_and_limit_states_use_data_colours_instead_of_the_accent()
	{
		var surface = WidgetSurface(new { connection = _connectionId.ToString("D"), metric = "rolling", accentColor = "#112233" });
		var stale = Fixtures.Snapshot(_connectionId, ConnectionStatus.Stale, Fixtures.PercentMetric(percent: 30)) with
		{
			Failure = FailureCategory.Network,
			FetchedAt = DateTimeOffset.UtcNow.AddMinutes(-5)
		};
		ConnectionSnapshot current = stale;
		var controller = UsageTileWidget.BuildView(surface, _ => current);
		using var view = new UiView(surface, controller.Root);

		var gauge = UiNodeFind.ById(view.Tree.Root, "gauge")!;
		var status = UiNodeFind.ById(view.Tree.Root, "status")!;
		Assert.Multiple(() =>
		{
			Assert.That(gauge.Properties["levelColor"].GetString(), Is.EqualTo("#f59e0b"));
			Assert.That(status.Properties["color"].GetString(), Is.EqualTo("#f59e0b"));
		});

		current = Fixtures.Snapshot(_connectionId, ConnectionStatus.Ok, Fixtures.PercentMetric(percent: 100, reached: true, status: "rate-limited"));
		controller.Update();
		Assert.Multiple(() =>
		{
			Assert.That(UiNodeFind.ById(view.Tree.Root, "gauge")!.Properties["levelColor"].GetString(), Is.EqualTo("#ef4444"));
			Assert.That(UiNodeFind.ById(view.Tree.Root, "status")!.Properties["color"].GetString(), Is.EqualTo("#ef4444"));
			Assert.That(UiText.All(view.Tree.Root), Has.Some.EqualTo("Limit reached"));
		});
	}

	[Test]
	public void The_tile_footer_counts_down_to_the_supplied_reset_time()
	{
		var resetsAt = DateTimeOffset.UtcNow.AddHours(2).AddMinutes(30).AddSeconds(30);
		var surface = WidgetSurface(Data());
		var controller = UsageTileWidget.BuildView(surface, _ => Fixtures.Snapshot(
			_connectionId,
			ConnectionStatus.Ok,
			Fixtures.PercentMetric(percent: 30, resetsAt: resetsAt)));
		using var view = new UiView(surface, controller.Root);

		Assert.That(UiText.All(view.Tree.Root), Has.Some.Contains("Resets in 2h"));
	}

	[Test]
	public void Countdown_formatting_uses_the_supplied_reset_timestamp()
	{
		var now = new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);
		Assert.Multiple(() =>
		{
			Assert.That(UsageText.Countdown(now.AddDays(3).AddHours(4), now), Is.EqualTo("3d 4h"));
			Assert.That(UsageText.Countdown(now.AddHours(2).AddMinutes(15), now), Is.EqualTo("2h 15m"));
			Assert.That(UsageText.Countdown(now.AddMinutes(45), now), Is.EqualTo("45m"));
			Assert.That(UsageText.Countdown(now.AddSeconds(30), now), Is.EqualTo("<1m"));
			Assert.That(UsageText.Countdown(now.AddMinutes(-1), now), Is.EqualTo("Resets now"));
		});
	}

	[Test]
	public void A_high_supplied_percentage_turns_the_gauge_amber_and_full_turns_it_red()
	{
		var surface = WidgetSurface(Data());
		ConnectionSnapshot current = Fixtures.Snapshot(_connectionId, ConnectionStatus.Ok, Fixtures.PercentMetric(percent: 85));
		var controller = UsageTileWidget.BuildView(surface, _ => current);
		using var view = new UiView(surface, controller.Root);

		Assert.That(UiNodeFind.ById(view.Tree.Root, "gauge")!.Properties["levelColor"].GetString(), Is.EqualTo("#f59e0b"));

		current = Fixtures.Snapshot(_connectionId, ConnectionStatus.Ok, Fixtures.PercentMetric(percent: 100));
		controller.Update();
		Assert.Multiple(() =>
		{
			Assert.That(UiNodeFind.ById(view.Tree.Root, "gauge")!.Properties["levelColor"].GetString(), Is.EqualTo("#ef4444"));
			Assert.That(UiNodeFind.ById(view.Tree.Root, "value")!.Properties["color"].GetString(), Is.EqualTo("#ef4444"));
		});
	}

	[Test]
	public void Metric_picker_merges_live_metrics_and_keeps_a_saved_metric_that_is_not_currently_supplied()
	{
		var connection = Fixtures.OpenCode(_connectionId, "My Go");
		var snapshot = Fixtures.Snapshot(_connectionId, ConnectionStatus.Ok,
			Fixtures.PercentMetric("rolling", "Rolling limit", percent: 10),
			Fixtures.PercentMetric("weekly.opus", "Weekly Opus", percent: 20));
		var options = WidgetPickers.LoadMetricOptions(
			[connection],
			connection.Id.ToString("D"),
			"saved.only",
			connection.Id.ToString("D"),
			id => id == connection.Id ? snapshot : null,
			null);

		var values = options.Select(option => option.Value).ToList();
		var saved = options.Single(option => option.Value == "saved.only");
		Assert.Multiple(() =>
		{
			Assert.That(values, Does.Contain("rolling"), "live snapshot metric");
			Assert.That(values, Does.Contain("weekly.opus"), "live-only metric");
			Assert.That(values, Does.Contain("weekly"), "static metric missing from the snapshot is still offered");
			Assert.That(values, Does.Contain("monthly"), "static metric missing from the snapshot is still offered");
			Assert.That(values, Does.Contain("saved.only"), "saved metric is preserved");
			Assert.That(LocalizedTexts.Resolve(saved.Label!), Is.EqualTo("saved.only (not currently supplied)"));
		});
	}

	[Test]
	public void The_tile_configuration_offers_connection_and_metric_pickers_and_appearance()
	{
		var connections = new List<ProviderConnection> { Fixtures.OpenCode(_connectionId, "My Go") };
		var surface = new UiSurface
		{
			Kind = UiSurfaceKinds.Config,
			SessionMode = UiSessionModes.Exclusive,
			Attributes = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
			{
				[UiConfigSurfaceAttributes.EntryPoint] = JsonSerializer.SerializeToElement("widget-config"),
				[UiConfigSurfaceAttributes.WidgetType] = JsonSerializer.SerializeToElement("com.itaimarom.ai-usage-hub::usage-tile"),
				[UiConfigSurfaceAttributes.WidgetData] = JsonSerializer.SerializeToElement(new { connection = _connectionId.ToString("D"), metric = "rolling" })
			}
		};

		using var view = new UiView(surface, UsageTileWidget.BuildConfiguration(surface, connections));

		Assert.Multiple(() =>
		{
			Assert.That(UiNodeFind.ById(view.Tree.Root, "connection"), Is.Not.Null);
			Assert.That(UiNodeFind.ById(view.Tree.Root, "metric"), Is.Not.Null);
			Assert.That(UiNodeFind.ById(view.Tree.Root, "backgroundColor"), Is.Not.Null);
			Assert.That(UiNodeFind.ById(view.Tree.Root, "accentColor"), Is.Not.Null);
			Assert.That(UiNodeFind.ById(view.Tree.Root, "flows"), Is.Not.Null);
			var connectionNode = UiNodeFind.ById(view.Tree.Root, "connection")!;
			Assert.That(connectionNode.Properties["options"].ToString(), Does.Contain("My Go"));
		});
	}
}

[TestFixture]
public sealed class UsageBoardWidgetTests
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
				[UiWidgetSurfaceAttributes.WidgetType] = JsonSerializer.SerializeToElement("com.itaimarom.ai-usage-hub::usage-board"),
				[UiWidgetSurfaceAttributes.Data] = JsonSerializer.SerializeToElement(data ?? new { })
			}
		};
	}

	private static object TwoRows(bool showTotal = true) => new
	{
		row1Connection = _a.ToString("D"),
		row1Metric = "spend",
		row2Connection = _b.ToString("D"),
		row2Metric = "spend",
		showTotal
	};

	private static ConnectionSnapshot Snapshot(Guid id, ConnectionStatus status, params MetricSnapshot[] metrics)
	{
		return Fixtures.Snapshot(id, status, metrics) with { ConnectionName = id == _a ? "Account A" : "Account B" };
	}

	[Test]
	public void Two_matching_amount_rows_produce_a_clearly_labelled_computed_total()
	{
		var surface = WidgetSurface(TwoRows());
		var snapshots = new Dictionary<Guid, ConnectionSnapshot>
		{
			[_a] = Snapshot(_a, ConnectionStatus.Ok, Fixtures.AmountMetric("spend", 10m, 100m)),
			[_b] = Snapshot(_b, ConnectionStatus.Ok, Fixtures.AmountMetric("spend", 20m, 200m))
		};
		var controller = UsageBoardWidget.BuildView(surface, id => snapshots.GetValueOrDefault(id));
		using var view = new UiView(surface, controller.Root);

		var texts = UiText.All(view.Tree.Root);
		Assert.Multiple(() =>
		{
			Assert.That(texts, Has.Some.EqualTo("10 of 100 USD used"));
			Assert.That(texts, Has.Some.EqualTo("20 of 200 USD used"));
			Assert.That(texts, Has.Some.EqualTo("Selected total (computed)"));
			Assert.That(texts, Has.Some.EqualTo("Computed sum of 2 selected rows"));
			Assert.That(texts, Has.Some.EqualTo("30 USD used"));
		});
	}

	[Test]
	public void Duplicate_rows_do_not_double_count_the_computed_total()
	{
		var surface = WidgetSurface(new
		{
			row1Connection = _a.ToString("D"),
			row1Metric = "spend",
			row2Connection = _a.ToString("D"),
			row2Metric = "spend",
			row3Connection = _b.ToString("D"),
			row3Metric = "spend",
			showTotal = true
		});
		var snapshots = new Dictionary<Guid, ConnectionSnapshot>
		{
			[_a] = Snapshot(_a, ConnectionStatus.Ok, Fixtures.AmountMetric("spend", 10m, 100m)),
			[_b] = Snapshot(_b, ConnectionStatus.Ok, Fixtures.AmountMetric("spend", 20m, 200m))
		};
		var controller = UsageBoardWidget.BuildView(surface, id => snapshots.GetValueOrDefault(id));
		using var view = new UiView(surface, controller.Root);

		var texts = UiText.All(view.Tree.Root);
		Assert.Multiple(() =>
		{
			Assert.That(texts, Has.Some.EqualTo("Selected total (computed)"));
			Assert.That(texts, Has.Some.EqualTo("Computed sum of 2 selected rows"));
			Assert.That(texts, Has.Some.EqualTo("30 USD used"));
			Assert.That(texts, Has.None.EqualTo("40 USD used"));
		});
	}

	[Test]
	public void Percent_only_rows_never_produce_a_total()
	{
		var surface = WidgetSurface(TwoRows());
		var snapshots = new Dictionary<Guid, ConnectionSnapshot>
		{
			[_a] = Snapshot(_a, ConnectionStatus.Ok, Fixtures.PercentMetric("spend", "Quota", percent: 30)),
			[_b] = Snapshot(_b, ConnectionStatus.Ok, Fixtures.PercentMetric("spend", "Quota", percent: 50))
		};
		var controller = UsageBoardWidget.BuildView(surface, id => snapshots.GetValueOrDefault(id));
		using var view = new UiView(surface, controller.Root);

		Assert.That(UiText.All(view.Tree.Root), Has.None.EqualTo("Selected total (computed)"));
		Assert.That(UiText.All(view.Tree.Root), Has.None.Contains("80"));
	}

	[TestCase("window")]
	[TestCase("unit")]
	[TestCase("scope")]
	[TestCase("direction")]
	public void Totals_appear_only_when_rows_share_unit_window_scope_and_direction(string dimension)
	{
		var surface = WidgetSurface(TwoRows());
		var first = Fixtures.AmountMetric("spend", 10m, null, unit: "USD");
		var second = dimension switch
		{
			"window" => Fixtures.AmountMetric("spend", 20m, null, window: "Weekly"),
			"unit" => Fixtures.AmountMetric("spend", 20m, null, unit: "EUR"),
			"scope" => Fixtures.AmountMetric("spend", 20m, null, scope: "Account"),
			_ => Fixtures.AmountMetric("spend", 20m, null, direction: MetricDirection.Remaining)
		};
		var snapshots = new Dictionary<Guid, ConnectionSnapshot>
		{
			[_a] = Snapshot(_a, ConnectionStatus.Ok, first),
			[_b] = Snapshot(_b, ConnectionStatus.Ok, second)
		};
		var controller = UsageBoardWidget.BuildView(surface, id => snapshots.GetValueOrDefault(id));
		using var view = new UiView(surface, controller.Root);

		Assert.That(UiText.All(view.Tree.Root), Has.None.EqualTo("Selected total (computed)"), dimension);
	}

	[Test]
	public void A_stale_or_missing_row_hides_the_total()
	{
		var surface = WidgetSurface(TwoRows());
		var snapshots = new Dictionary<Guid, ConnectionSnapshot>
		{
			[_a] = Snapshot(_a, ConnectionStatus.Ok, Fixtures.AmountMetric("spend", 10m)),
			[_b] = Snapshot(_b, ConnectionStatus.Ok, Fixtures.AmountMetric("other", 20m))
		};
		var controller = UsageBoardWidget.BuildView(surface, id => snapshots.GetValueOrDefault(id));
		using var view = new UiView(surface, controller.Root);

		Assert.That(UiText.All(view.Tree.Root), Has.None.EqualTo("Selected total (computed)"));
		Assert.That(UiText.All(view.Tree.Root), Has.Some.EqualTo("Not supplied"));
	}

	[Test]
	public void A_single_row_never_shows_a_total_row()
	{
		var surface = WidgetSurface(new { row1Connection = _a.ToString("D"), row1Metric = "spend", showTotal = true });
		var snapshots = new Dictionary<Guid, ConnectionSnapshot>
		{
			[_a] = Snapshot(_a, ConnectionStatus.Ok, Fixtures.AmountMetric("spend", 10m))
		};
		var controller = UsageBoardWidget.BuildView(surface, id => snapshots.GetValueOrDefault(id));
		using var view = new UiView(surface, controller.Root);

		Assert.That(UiText.All(view.Tree.Root), Has.None.EqualTo("Selected total (computed)"));
	}

	[Test]
	public void The_total_can_be_switched_off()
	{
		var surface = WidgetSurface(TwoRows(showTotal: false));
		var snapshots = new Dictionary<Guid, ConnectionSnapshot>
		{
			[_a] = Snapshot(_a, ConnectionStatus.Ok, Fixtures.AmountMetric("spend", 10m)),
			[_b] = Snapshot(_b, ConnectionStatus.Ok, Fixtures.AmountMetric("spend", 20m))
		};
		var controller = UsageBoardWidget.BuildView(surface, id => snapshots.GetValueOrDefault(id));
		using var view = new UiView(surface, controller.Root);

		Assert.That(UiText.All(view.Tree.Root), Has.None.EqualTo("Selected total (computed)"));
	}

	[Test]
	public void An_error_row_shows_the_failure_and_no_old_value()
	{
		var surface = WidgetSurface(TwoRows());
		var snapshots = new Dictionary<Guid, ConnectionSnapshot>
		{
			[_a] = Snapshot(_a, ConnectionStatus.Ok, Fixtures.AmountMetric("spend", 10m)),
			[_b] = new ConnectionSnapshot
			{
				ConnectionId = _b,
				ProviderId = "opencode-go",
				ConnectionName = "Account B",
				Status = ConnectionStatus.Error,
				Failure = FailureCategory.Entitlement,
				AttemptedAt = DateTimeOffset.UtcNow
			}
		};
		var controller = UsageBoardWidget.BuildView(
			surface,
			id => snapshots.GetValueOrDefault(id),
			metricLabels: (_, metricId) => $"Configured {metricId}");
		using var view = new UiView(surface, controller.Root);

		var texts = UiText.All(view.Tree.Root);
		Assert.Multiple(() =>
		{
			Assert.That(texts, Has.Some.EqualTo("Not entitled"));
			Assert.That(texts, Has.Some.EqualTo("Configured spend"), "a failed row keeps its metric identity");
			Assert.That(texts, Has.Some.EqualTo("Account B"), "the connection stays in the sub-line when there is no failure detail");
			Assert.That(texts, Has.None.EqualTo("20 USD used"));
		});
	}

	[Test]
	public void A_stale_row_is_marked_and_its_total_is_hidden()
	{
		var surface = WidgetSurface(TwoRows());
		var snapshots = new Dictionary<Guid, ConnectionSnapshot>
		{
			[_a] = Snapshot(_a, ConnectionStatus.Ok, Fixtures.AmountMetric("spend", 10m)),
			[_b] = Snapshot(_b, ConnectionStatus.Stale, Fixtures.AmountMetric("spend", 20m)) with { Failure = FailureCategory.Network }
		};
		var controller = UsageBoardWidget.BuildView(surface, id => snapshots.GetValueOrDefault(id));
		using var view = new UiView(surface, controller.Root);

		var texts = UiText.All(view.Tree.Root);
		Assert.Multiple(() =>
		{
			Assert.That(texts, Has.Some.EqualTo("20 USD used"));
			Assert.That(texts, Has.Some.Contains("Stale"));
			Assert.That(texts, Has.None.EqualTo("Selected total (computed)"));
		});
	}

	[Test]
	public void An_empty_board_shows_onboarding_text()
	{
		var surface = WidgetSurface(new { });
		var controller = UsageBoardWidget.BuildView(surface, _ => null);
		using var view = new UiView(surface, controller.Root);

		Assert.That(UiText.All(view.Tree.Root), Has.Some.EqualTo("No metrics yet. Add items in the widget settings."));
	}

	[Test]
	public void The_sample_preview_reads_nothing_live()
	{
		var surface = new UiSurface
		{
			Kind = UiSurfaceKinds.Preview,
			SessionMode = UiSessionModes.Shared,
			Attributes = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
			{
				[UiWidgetSurfaceAttributes.WidgetType] = JsonSerializer.SerializeToElement("com.itaimarom.ai-usage-hub::usage-board"),
				[UiWidgetSurfaceAttributes.Sample] = JsonSerializer.SerializeToElement(true),
				[UiWidgetSurfaceAttributes.Data] = JsonSerializer.SerializeToElement(new { })
			}
		};
		var controller = UsageBoardWidget.BuildView(surface, _ => throw new InvalidOperationException("sample must not read snapshots"));
		using var view = new UiView(surface, controller.Root);

		Assert.That(UiText.All(view.Tree.Root), Has.Some.EqualTo("Sample: rolling limit"));
		Assert.That(UiText.All(view.Tree.Root), Has.None.EqualTo("Selected total (computed)"));
	}

	[Test]
	public void Board_rows_draw_a_bar_only_when_a_percentage_exists_and_use_theme_roles()
	{
		var surface = WidgetSurface(new
		{
			row1Connection = _a.ToString("D"),
			row1Metric = "percent",
			row2Connection = _a.ToString("D"),
			row2Metric = "amount"
		});
		var snapshots = new Dictionary<Guid, ConnectionSnapshot>
		{
			[_a] = Snapshot(_a, ConnectionStatus.Ok, Fixtures.PercentMetric("percent", "Quota", percent: 30), Fixtures.AmountMetric("amount", 10m))
		};
		var controller = UsageBoardWidget.BuildView(surface, id => snapshots.GetValueOrDefault(id));
		using var view = new UiView(surface, controller.Root);

		var root = UiNodeFind.ById(view.Tree.Root, "root")!;
		var firstRow = UiNodeFind.ById(view.Tree.Root, "row-0")!;
		var firstValue = UiNodeFind.ById(view.Tree.Root, "row-0-value")!;
		var bar = UiNodeFind.ById(view.Tree.Root, "row-0-bar")!;
		Assert.Multiple(() =>
		{
			Assert.That(root.Properties.ContainsKey("padding"), Is.True);
			Assert.That(root.Properties.ContainsKey("background"), Is.False);
			Assert.That(firstRow.Properties["fill"].GetBoolean(), Is.True, "rows share the board's height");
			Assert.That(firstValue.Properties.ContainsKey("color"), Is.False, "normal values follow the theme text role");
			Assert.That(bar.Properties["end"].GetDouble(), Is.EqualTo(0.3));
			Assert.That(UiNodeFind.ById(view.Tree.Root, "row-1-bar"), Is.Null, "no bar without a percentage");
			Assert.That(UiNodeFind.ById(view.Tree.Root, "row-1-value"), Is.Not.Null);
		});
	}

	[Test]
	public void Board_rows_show_a_reset_countdown_and_warn_above_eighty_percent()
	{
		var surface = WidgetSurface(new
		{
			row1Connection = _a.ToString("D"),
			row1Metric = "rolling"
		});
		var resetsAt = DateTimeOffset.UtcNow.AddHours(1).AddMinutes(30).AddSeconds(30);
		var snapshots = new Dictionary<Guid, ConnectionSnapshot>
		{
			[_a] = Snapshot(_a, ConnectionStatus.Ok, Fixtures.PercentMetric("rolling", "Rolling limit", percent: 85, resetsAt: resetsAt))
		};
		var controller = UsageBoardWidget.BuildView(surface, id => snapshots.GetValueOrDefault(id));
		using var view = new UiView(surface, controller.Root);

		var texts = UiText.All(view.Tree.Root);
		var bar = UiNodeFind.ById(view.Tree.Root, "row-0-bar")!;
		Assert.Multiple(() =>
		{
			Assert.That(texts, Has.Some.Contains("Resets in 1h"));
			Assert.That(bar.Properties["startColor"].GetString(), Is.EqualTo("#f59e0b"));
			Assert.That(bar.Properties["endColor"].GetString(), Is.EqualTo("#f59e0b"));
		});
	}

	[Test]
	public void The_board_configuration_has_row_pickers_total_toggle_and_appearance()
	{
		var connections = new List<ProviderConnection> { Fixtures.OpenCode(_a, "My Go") };
		var surface = new UiSurface
		{
			Kind = UiSurfaceKinds.Config,
			SessionMode = UiSessionModes.Exclusive,
			Attributes = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
			{
				[UiConfigSurfaceAttributes.EntryPoint] = JsonSerializer.SerializeToElement("widget-config"),
				[UiConfigSurfaceAttributes.WidgetType] = JsonSerializer.SerializeToElement("com.itaimarom.ai-usage-hub::usage-board"),
				[UiConfigSurfaceAttributes.WidgetData] = JsonSerializer.SerializeToElement(new { row1Connection = _a.ToString("D"), row1Metric = "rolling" })
			}
		};

		using var view = new UiView(surface, UsageBoardWidget.BuildConfiguration(surface, connections));

		Assert.Multiple(() =>
		{
			for (var row = 1; row <= UsageBoardWidget.MaxRows; row++)
			{
				Assert.That(UiNodeFind.ById(view.Tree.Root, UsageBoardWidget.ConnectionKey(row)), Is.Not.Null);
				Assert.That(UiNodeFind.ById(view.Tree.Root, UsageBoardWidget.MetricKey(row)), Is.Not.Null);
			}

			Assert.That(UiNodeFind.ById(view.Tree.Root, UsageBoardWidget.ShowTotalKey), Is.Not.Null);
			Assert.That(UiNodeFind.ById(view.Tree.Root, "backgroundColor"), Is.Not.Null);
		});
	}
}

internal static class UiText
{
	public static IReadOnlyList<string> All(UiNode root)
	{
		var texts = new List<string>();
		Collect(root, texts);
		return texts;
	}

	private static void Collect(UiNode node, List<string> texts)
	{
		foreach (var pair in node.Properties)
		{
			if (pair.Key != "text")
			{
				continue;
			}

			if (pair.Value.ValueKind == JsonValueKind.String && pair.Value.GetString() is { } text)
			{
				texts.Add(text);
			}
			else if (pair.Value.ValueKind == JsonValueKind.Object &&
				pair.Value.TryGetProperty("$localized", out var localized) &&
				localized.TryGetProperty("key", out var keyElement) &&
				keyElement.GetString() is { } key &&
				Strings.LocalizationCatalog.TryGetTemplate("en", key, out var template))
			{
				texts.Add(template);
			}
		}

		foreach (var child in node.Children)
		{
			Collect(child, texts);
		}
	}
}

internal static class UiNodeFind
{
	public static UiNode? ById(UiNode node, string id)
	{
		if (node.Id.EndsWith(id, StringComparison.Ordinal))
		{
			return node;
		}

		foreach (var child in node.Children)
		{
			if (ById(child, id) is { } found)
			{
				return found;
			}
		}

		return null;
	}
}
