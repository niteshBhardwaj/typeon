using System.Windows.Forms;

namespace WritingAssistant;

internal class PassiveCardButton(Func<Form?, bool> keepEditorFocus) : Button
{
    protected override void WndProc(ref Message message)
    {
        if (message.Msg is 0x0201 or 0x0203 && keepEditorFocus(FindForm()))
        {
            // Keep the normal mouse click and capture without moving keyboard focus into the card.
            SetStyle(ControlStyles.Selectable, false);
            try { base.WndProc(ref message); }
            finally { SetStyle(ControlStyles.Selectable, true); }
            return;
        }
        base.WndProc(ref message);
    }
}
