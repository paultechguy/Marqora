# Marqora vNext - What's New

<!--
    Notes for the next release, written as each change lands: a ## section per feature, and a
    paragraph with a bold lead per fix under ## Fixes. Write for someone deciding whether to
    download the release, not for someone reading the diff.

    build\New-ReleaseNotes.ps1 moves everything here into docs\releases\v<version>.md, drops
    any heading with nothing under it, and puts this stub back.
-->

## Open a picture in its own window

Double-click a picture in the preview to open it in a window of its own, the way you already can
with a diagram. Hovering over a picture outlines it and shows *Double-click to open*. The
preview's right-click menu offers **Open Image** and **Open Image Maximized** too. Double-click
the same picture again, from any tab, and its window comes to the front instead of opening a
second one. Open as many as you like; closing Marqora closes them all.

The window opens at the picture's size, no larger than your screen. A picture too big for the
window is shrunk to fit, and a small one is shown at its real size rather than blown up.

- **Zoom and pan.** The wheel zooms toward the pointer, and dragging moves the picture around.
  Double-click switches between fitted and real size at the spot you clicked. Ctrl+= and Ctrl+-
  zoom, Ctrl+9 or F fits, and the arrow keys pan. A small zoom bar appears while the pointer is
  over the window.
- **Actual size.** Ctrl+0, the **100%** button or **Actual Size** shows the picture at one
  picture pixel per screen pixel. The window grows to fit it, as far as your screen allows.
- **What the file records.** The title shows the pixel size, and the DPI when the file records
  one. Press **I** for the info panel: the file's name, folder (click it to open the folder),
  format, size and date; the picture's resolution, color depth, transparency and frames; and
  for a photo, the camera, lens, date taken, exposure and location. Only what the file actually
  records is shown, and nothing is ever looked up online.
- **Right-click** for **Copy Image**, **Open in Default App**, **Show in Folder**, **Fit**,
  **Actual Size** and **Image Info**.
- **It keeps up.** Save a change to the picture in another program and the window shows it. If
  the file is deleted, the window keeps the last picture and its title says *(deleted)*.
- **SVG drawings** are drawn the way the preview draws them, text and all. Anything a drawing
  names on the web is left out, so opening one fetches nothing.

A picture Windows cannot show still opens, with its details and buttons for **Open in Default
App** and **Show in Folder**.

To have picture windows open maximized, turn on **Maximize opened images** in
**Preferences > Preview**, under *Diagrams and pictures*. Hold Shift while double-clicking to
get the other kind of window for that one picture.

## Fixes

**A picture saved in another program updates in the preview.** If you edited a picture a
document shows, in Paint or any other program, the preview kept showing the old one. It now
shows the new picture a moment after you save it, without redrawing the rest of the document or
moving where you were reading.

**The teal bar follows the caret into tables.** In Side by Side view, the preview marks the
block the caret is in with a teal bar in its left margin. With the caret in a table it showed
nothing at all. It now marks the row the caret is on, and moves with the caret through the table.
