using MacroDeck.Ui.Components;
using MacroDeck.Ui.Dsl;
using MacroDeck.Ui.Model.Nodes;

namespace ItaiMarom.AiUsagePlugin.Pages;

/// <summary>
/// Wraps a dialog view in a padded stack. The root is deliberately not filling, so a taller view keeps
/// its natural height and the modal body scrolls instead of squeezing the last children to zero height.
/// </summary>
internal static class ModalChrome
{
	public static UiElement Wrap(UiElement content)
	{
		return new UiStack
		{
			Key = "modal-root",
			Padding = UiSize.FromBasis(0.035),
			Children = [content]
		};
	}
}
