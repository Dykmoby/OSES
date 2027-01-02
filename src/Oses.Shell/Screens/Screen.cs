using Oses.Shell.Input;
using Oses.Shell.Ui;
using Raylib_cs;

namespace Oses.Shell.Screens;

/// <summary>A hint in the bottom bar; tapping it does the same as pressing the button.</summary>
internal readonly record struct Hint(Glyph Glyph, string Label, Act Action);

/// <summary>A note after the name of a file in the status bar. Without a text there is only the name.</summary>
internal readonly record struct Badge(string Text, Color Color, Icon? Icon = null);

internal abstract class Screen
{
    public App App { get; set; } = null!;

    /// <summary>Title in the status bar (full screens). Empty: the OSES lettering.</summary>
    public virtual string Title => "";

    /// <summary>The title is the name of a file: when it is cut, the extension stays.</summary>
    public virtual Badge? Badge => null;

    /// <summary>A full screen is drawn on the dark panel (<see cref="Theme.Content"/>), not on the console's body.</summary>
    public virtual bool HasPanel => true;

    /// <summary>False for a screen that takes the whole picture; without hints it gets the place of their bar too.</summary>
    public virtual bool HasStatusBar => true;

    /// <summary>An overlay that is not worth showing yet: its work may be done in a moment.</summary>
    public virtual bool Hidden => false;

    /// <summary>Work goes on that the screensaver, which stops this process, must not interrupt.</summary>
    public virtual bool HoldsScreensaver => false;

    /// <summary>
    /// It holds the screensaver for hours, so after a minute without input the app calls <see cref="DrawRest"/> instead
    /// of <see cref="Draw"/>, also when a dialog is open over it. The input that ends this does nothing else.
    /// </summary>
    public virtual bool DrawsRest => false;

    /// <summary>
    /// A nearly black picture that leaves no mark on the panel: <paramref name="place"/> changes now and then, and
    /// everything must move with it. Called once a second.
    /// </summary>
    public virtual void DrawRest(int place) { }

    /// <summary>Overlays (dialogs) are drawn over the screen below them, dimmed.</summary>
    public virtual bool IsOverlay => false;

    /// <summary>True while something animates (spinner, progress): the app keeps redrawing at ~30 fps.</summary>
    public virtual bool Animating => false;

    public virtual IReadOnlyList<Hint> Hints => [];

    /// <summary>The picture leaves before the shell exits: how far it has gone down (px) and how dark it is (0–1).</summary>
    public virtual (float Drop, float Darkness) Leaving => default;

    /// <summary>Heard when the screen opens and when it closes.</summary>
    public virtual Sfx OpenSound => Sfx.Confirm;
    public virtual Sfx CloseSound => Sfx.Back;

    /// <summary>Called every tick while the screen is on top. Call <see cref="App.Invalidate"/> when the picture changes.</summary>
    public abstract void Update(InputFrame input);

    public abstract void Draw();

    /// <summary>Called once when pushed (App is set): start loading here, not in the constructor.</summary>
    public virtual void OnOpen() { }

    /// <summary>The screen became the top one again (a screen above it closed).</summary>
    public virtual void OnResume() { }

    public virtual void OnClose() { }

    protected void Close() => App.Pop(this);
}
