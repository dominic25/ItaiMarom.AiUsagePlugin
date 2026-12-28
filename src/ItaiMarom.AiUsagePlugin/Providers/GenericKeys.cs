namespace ItaiMarom.AiUsagePlugin.Providers;

/// <summary>Config entry keys for the generic HTTP/JSON connector. Stored keys are contracts: never rename.</summary>
internal static class GenericKeys
{
	public const string Url = "url";
	public const string Method = "method";
	public const string Auth = "auth";
	public const string HeaderName = "headerName";
	public const string QueryParam = "queryParam";
	public const string Username = "username";
	public const string AllowInsecureHttp = "allowInsecureHttp";
	public const string HeadersJson = "headersJson";
	public const string Body = "body";
	public const string MappingJson = "mappingJson";
	public const string MoreMetricsJson = "moreMetricsJson";
	public const string ModelsJson = "modelsJson";
	public const string LinksJson = "linksJson";
	public const string StatusFeedUrl = "statusFeedUrl";

	public const string MetricId = "metricId";
	public const string MetricLabel = "metricLabel";
	public const string MetricPath = "metricPath";
	public const string MetricAggregate = "metricAggregate";
	public const string MetricUnit = "metricUnit";
	public const string MetricDirection = "metricDirection";
	public const string MetricLimitPath = "metricLimitPath";
	public const string MetricPercentPath = "metricPercentPath";
	public const string MetricWindow = "metricWindow";
	public const string MetricScope = "metricScope";
	public const string MetricResetsAtPath = "metricResetsAtPath";
	public const string MetricExpiresAtPath = "metricExpiresAtPath";
	public const string MetricStatusPath = "metricStatusPath";
	public const string MetricLimitReachedPath = "metricLimitReachedPath";

	/// <summary>Primary credential for the chosen auth type (token, API key, password or cookie).</summary>
	public const string Secret = "secret";

	/// <summary>JSON object of header name to value extracted from a pasted cURL command, stored encrypted.</summary>
	public const string ExtraSecretHeaders = "extraSecretHeaders";

	/// <summary>JSON object of query parameter name to value extracted from a pasted cURL command, stored encrypted.</summary>
	public const string ExtraQueryParams = "extraQueryParams";

	public static readonly string[] AuthTypes = ["none", "bearer", "header", "query", "basic", "cookie", "custom"];

	public static readonly string[] Aggregates = ["first", "sum", "count", "min", "max"];
}

internal sealed record GenericLink(string Label, Uri Url);
