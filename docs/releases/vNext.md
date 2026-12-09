# Marqora vNext - What's New

<!--
    Notes for the next release, written as each change lands: a ## section per feature, and a
    paragraph with a bold lead per fix under ## Fixes. Write for someone deciding whether to
    download the release, not for someone reading the diff.

    build\New-ReleaseNotes.ps1 moves everything here into docs\releases\v<version>.md, drops
    any heading with nothing under it, and puts this stub back.
-->

## The preview follows scrolling, not every caret move

In Split view with scrolling synchronized, the preview used to follow the caret, moving a step
for every line you arrowed through even when the source pane itself had not moved. It now
follows the source's scrolling instead: the preview stays still while you read and edit a screen
of text, moves when the source scrolls, and in between moves only as far as it must to keep the
caret in view, beside a tall diagram for instance.

This is the new default. To have the old behavior back, set **Preferences > Preview > Preview
follows** to **The caret**.

## A splash screen at startup

Marqora now opens with a splash screen while the main window is being built: the logo and name,
and along the bottom the version, whether you are running the x64 or ARM64 build, the license
and the project's address on GitHub. It stays for about two and a half seconds, or until the
window is ready if that takes longer, and a click closes it sooner. Anything you type goes
straight to the editor underneath.

To start without it, turn off **Show the splash screen** in **Preferences > Files**.

## Fixes

**Switching tabs keeps each preview where you left it.** With scroll sync off, or in Preview
view, the tab you switched to could land at the line the previous tab was showing rather than
its own, once its diagrams and math had finished drawing. Each tab now goes back to its own
place.

**Preferences keeps up with the toolbar and the View menu.** Preferences stays open while you
work, but a setting changed elsewhere in the meantime, such as scroll sync from the toolbar or
word wrap from the View menu, left its box in Preferences showing the old value. It now updates
as the setting changes.

**Turning scroll sync off again puts the preview back.** Turning sync on lines the preview up
with the source, which can move it a long way. If you turn sync straight back off, from the
toolbar, the View menu or Preferences' Cancel, without scrolling or moving the caret in between,
the preview now returns to where it was rather than staying where sync put it.
