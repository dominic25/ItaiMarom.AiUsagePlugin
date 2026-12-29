using MacroDeck.Ui.Dsl;

namespace ItaiMarom.AiUsagePlugin.Widgets;

/// <summary>A widget view controller: the root element, snapshot updates and cleanup.</summary>
internal interface IUsageWidgetController : IDisposable
{
	UiElement Root { get; }

	void Update();
}
