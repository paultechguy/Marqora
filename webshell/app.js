/*
  Marqora preview shell.

  Both panes live in one WebView so scroll synchronization is a local calculation rather
  than a round trip through the host. The host owns state and markdown rendering; this
  file owns presentation and input, and the two talk over a small JSON message bridge.

  Every message is { type, payload }. Inbound ones name a handler in the `handlers` map
  near the foot of this file and outbound ones go through post(); those two are the list,
  and an inventory repeated up here only ever drifts out of date. A handful expect a reply:
  the request* messages each come back as one post of their own.

  Neither pane draws its own context menu. Monaco's and Chromium's are both switched off,
  and a right-click is reported to the host, which shows a WinUI flyout instead - one menu
  toolkit for the whole app, and one file deciding how every menu in it looks.
*/

(function () {
  'use strict';

  // ------------------------------------------------------------------ bridge

  var webview = window.chrome && window.chrome.webview ? window.chrome.webview : null;

  /*
    The format brush, while the host has it armed.

    A mouse button let go over the source pane's text paints: after a drag, the selection;
    after a click, the phrase or word under it, which is what Paste Format does with a bare
    caret. Only the text area counts - not the gutter, the scrollbar or a widget - and only the
    source pane: the preview never changes the source, so it has no hook here at all.

    Escape puts the brush down, and so does a click on its button. The editor losing focus does
    not: a click on that button takes focus first, and a brush put down by the blur would be armed
    again by the click that followed. Nothing else can paint - the preview has no hook - so a
    brush left armed while the keyboard is elsewhere does no harm. A tab or view switch, a
    read-only tab and a new copy are the host's to notice.
  */
  function wireFormatBrush(editor) {
    var types = state.monaco.editor.MouseTargetType;

    editor.onMouseUp(function (e) {
      if (!state.formatBrush || !e.event.leftButton) { return; }
      if (e.target.type !== types.CONTENT_TEXT && e.target.type !== types.CONTENT_EMPTY) { return; }

      post('command', { name: 'formatPainter.brush' });
    });

    editor.onKeyDown(function (e) {
      if (!state.formatBrush || e.keyCode !== state.monaco.KeyCode.Escape) { return; }

      e.preventDefault();
      e.stopPropagation();
      post('command', { name: 'formatPainter.disarm' });
    });

  }

  function post(type, payload) {
    if (!webview) { return; }
    try {
      webview.postMessage(JSON.stringify({ type: type, payload: payload || {} }));
    } catch (err) {
      /* The host has gone away; nothing useful to do from here. */
    }
  }

  // Script errors inside a WebView are invisible otherwise, so forward them to Serilog.
  function report(level, message, detail) {
    post('log', { level: level, message: String(message), detail: detail ? String(detail) : '' });
  }


  window.addEventListener('error', function (e) {
    report('error', e.message, e.error && e.error.stack ? e.error.stack : e.filename + ':' + e.lineno);
  });

  window.addEventListener('unhandledrejection', function (e) {
    var reason = e.reason || {};
    report('error', reason.message || 'Unhandled promise rejection', reason.stack || '');
  });

  // ------------------------------------------------------------------- state

  var els = {
    root: document.getElementById('root'),
    sourcePane: document.getElementById('source-pane'),
    previewPane: document.getElementById('preview-pane'),
    preview: document.getElementById('preview'),
    splitter: document.getElementById('splitter'),
    monacoHost: document.getElementById('monaco-host'),
    monacoHostBottom: document.getElementById('monaco-host-bottom'),
    sourceGrip: document.getElementById('source-grip'),
    sourceSplitter: document.getElementById('source-splitter'),
    zoomBadge: document.getElementById('zoom-badge'),
    linkStatus: document.getElementById('link-status'),
    bookmarkRail: document.getElementById('bookmark-rail'),
    caretBar: document.getElementById('caret-bar'),
    boot: document.getElementById('boot')
  };

  /*
    The size the source pane is at 100% zoom, before a preference has arrived.

    Zoom multiplies this rather than replacing it, so the two stay independent: changing the
    preferred size does not lose the zoom the user is on, and zooming does not overwrite the
    preference. The live value is state.sourceFontBase; this is only what it starts at, and
    it matches TypographyDefaults.SourceFontSize on the host side.
  */
  var SOURCE_BASE_FONT_PX = 14;

  /*
    The blank the source pane keeps below the last line: room to work on it without it sitting
    on the bottom frame, and nothing beyond that. Roughly five lines at the default size. See
    scrollBeyondLastLine where the editor is created for why this is a fixed cushion rather
    than Monaco's own whole-viewport version of it.
  */
  var SOURCE_TRAILING_PADDING_PX = 96;
  var ZOOM_STEPS = [50, 67, 75, 80, 90, 100, 110, 125, 150, 175, 200, 250, 300, 350, 400, 450, 500];

  /*
    The font stacks app.css ships with, read once at startup.

    Read here rather than restated on the host side, so that the stylesheet stays the one
    place a default font is written down. Captured now because a preference will overwrite
    these very custom properties later, and after that getComputedStyle would report the
    user's choice rather than the default it replaced.

    The host shows these next to the "(default)" entry in the font pickers, which otherwise
    asks the user to choose something without saying what they already have.
  */
  var DEFAULT_FONTS = (function () {
    var root = getComputedStyle(document.documentElement);

    return {
      mono: root.getPropertyValue('--mq-font-mono').trim(),
      ui: root.getPropertyValue('--mq-font-ui').trim()
    };
  }());

  var state = {
    /*
      The editor the user is working in. With the source split, the active half's - and the
      active half is what every command, find, navigation and caret report acts on - so most of
      this file can go on saying "the editor" and mean the right one. Unsplit, the top editor.
      See the "split source" section.
    */
    editor: null,

    // Both editors over the active tab's model: the top, always, and the bottom, created the
    // first time any tab is split and kept from then on. See ensureBottomEditor.
    editors: { top: null, bottom: null },
    activeHalf: 'top',

    /*
      The options every editor shares, as last set: the source of truth for creating the bottom
      editor late. Every handler that changes an editor option goes through setEditorOptions,
      which writes here as well, so a second editor made after the user changed tab size, line
      numbers or the font starts out matching the first.
    */
    editorOptions: {},

    // The current-line band the preference asks for: 'line' or 'none'. Only the active half
    // draws it; see lineBandFor.
    lineBand: 'line',
    monaco: null,
    /*
      Read back off the document rather than assumed. The head script has already set
      data-theme from the address the host navigated to, so this agrees with what is on
      screen from the first line - which is what gets Monaco created in the right theme
      (monacoThemeName) instead of built dark and re-themed once setTheme lands.
    */
    theme: document.documentElement.getAttribute('data-theme') === 'dark' ? 'Dark' : 'Light',
    viewMode: 'SideBySide',

    /*
      Every color theme, by id - { light, dark } - posted by the host each time the page says it
      is ready, ahead of anything else it sends, and the one in force. One theme for every
      document: it is how Marqora shows markdown, not something a document carries. See
      applyColorTheme.
    */
    colorThemes: {},

    /// Goes up with every set of palettes, because an edited theme keeps its id.
    colorThemesRevision: 0,
    colorTheme: 'default',

    // The theme everything that leaves the app is drawn in: the screen's, unless Preferences
    // names another for exports. Always an id the host has resolved, never "same as".
    exportColorTheme: 'default',
    scrollSync: true,

    // What the preview follows while synchronized: 'Caret', every caret move, or 'Scrolling',
    // the source's scrolling with the caret only kept in view. See followsScrolling.
    scrollFollow: 'Scrolling',
    sourceZoom: 100,
    previewZoom: 100,
    documentBaseUrl: '',
    lineMap: [],
    lineMapDirty: true,

    suppressEditorEvents: false,
    lastHtml: null,
    wordWrap: true,
    showWrapGlyph: false,
    sourceFontBase: SOURCE_BASE_FONT_PX,
    continueLists: true,
    repeatListNumbers: false,
    tableEditingKeys: true,
    alignTablesAsYouType: true,
    pasteTabularAsTable: false,
    separateDiagramLabels: true,

    /*
      One entry per open tab, keyed by the host's document id:

        model            a Monaco ITextModel, which carries that tab's undo history
        viewState        cursor, selection and scroll, captured when the tab is left
        html             the last rendered preview, so returning to a tab is instant
        previewScrollTop where the preview was, restored on return
        previewTopLine   the same as a source line, which survives the redraw; see
                         rememberActiveTab

      Keeping a model per tab rather than calling setValue is what makes undo, cursor and
      scroll survive a tab switch.
    */
    tabs: {},
    activeTabId: null,

    // The file the active tab was last shown from. See activateTab: a move to another folder
    // is the one reason to redraw a tab that is already showing.
    activeTabPath: null,

    /*
      A Find command asked for while only the preview was showing, held until the source
      pane is back on screen. The widget cannot open on a pane that is display:none, so the
      command waits for the setViewMode the host sends back. See runFindCommand.
    */
    pendingFind: null,

    /*
      Whether the outline panel is open and so wants to be told where the preview is.

      Off until the host asks. Scrolling is continuous and the panel is usually closed, so
      reporting unconditionally would put a message on the bridge for every frame of every
      scroll in exchange for nothing. See reportViewportLine.
    */
    outlineTracking: false,

    /* The last line reported, so an unchanged answer is not sent twice. */
    reportedViewportLine: -1
  };

  // Which pane initiated the current programmatic scroll, so the other side's scroll
  // handler can ignore the echo instead of fighting it.
  var syncOwner = null;
  var syncClearHandle = 0;

  /*
    A scroll of the source that arrived while the preview owned the sync, and was not the echo
    of the preview placing it.

    The editor's scroll handler has to ignore everything while the preview owns the sync,
    because it cannot otherwise tell the echo of placeSourceFromPreview from a wheel. But a
    wheel does sometimes land in those two frames, and nothing came back for it afterwards: the
    preview stayed wherever the preview had put itself, under a source that had since moved on.
    So the echo is recognized by the position it was sent to, anything else is remembered, and
    the source gets its turn once ownership clears.
  */
  var missedSourceScroll = false;
  var placedEditorScrollTop = null;

  function beginSync(owner) {
    syncOwner = owner;
    if (syncClearHandle) { cancelAnimationFrame(syncClearHandle); }
    syncClearHandle = requestAnimationFrame(function () {
      syncClearHandle = requestAnimationFrame(function () {
        syncOwner = null;
        syncClearHandle = 0;

        if (!missedSourceScroll) { return; }
        missedSourceScroll = false;

        // A view mode change settling has its own placement, and outranks a scroll it caused.
        if (pendingModeSwitch === null) { syncEditorToPreview(); }
      });
    });
  }

  function clamp(value, min, max) {
    return value < min ? min : (value > max ? max : value);
  }

  /*
    Temporary probe for the blank-document report. The page is hosted in a WebView that is
    collapsed until a document exists, so it first lays out at zero size; this records
    whether anything is still zero once content has arrived.
  */
  function reportLayout(tag) {
    try {
      var model = state.editor && state.editor.getModel();

      report('info', 'layout[' + tag + ']'
        + ' win=' + window.innerWidth + 'x' + window.innerHeight
        + ' root=' + els.root.clientWidth + 'x' + els.root.clientHeight
        + ' view=' + state.viewMode
        + ' src=' + els.sourcePane.clientWidth + 'x' + els.sourcePane.clientHeight
        + ' host=' + els.monacoHost.clientWidth + 'x' + els.monacoHost.clientHeight
        + ' prev=' + els.previewPane.clientWidth + 'x' + els.previewPane.clientHeight
        + ' editor=' + (state.editor ? 'yes' : 'no')
        + ' lines=' + (model ? model.getLineCount() : -1)
        + ' dom=' + els.preview.innerHTML.length
        + ' boot=' + (els.boot.classList.contains('is-hidden') ? 'hidden' : 'SHOWING'));
    } catch (err) {
      report('warning', 'Layout probe failed', err && err.message);
    }
  }

  // The WebView is resized by the host when the document surface becomes visible. Monaco
  // must be told, because it caches its dimensions and will not re-measure on its own.
  var resizeProbe = 0;

  window.addEventListener('resize', function () {
    layoutEditors();
    clampSourceSplit();
    state.lineMapDirty = true;

    if (resizeProbe) { clearTimeout(resizeProbe); }
    resizeProbe = setTimeout(function () { reportLayout('resize'); }, 250);
  });

  // ------------------------------------------------------------------- zoom

  function stepZoom(current, direction) {
    if (direction > 0) {
      for (var i = 0; i < ZOOM_STEPS.length; i++) {
        if (ZOOM_STEPS[i] > current) { return ZOOM_STEPS[i]; }
      }
      return ZOOM_STEPS[ZOOM_STEPS.length - 1];
    }
    for (var j = ZOOM_STEPS.length - 1; j >= 0; j--) {
      if (ZOOM_STEPS[j] < current) { return ZOOM_STEPS[j]; }
    }
    return ZOOM_STEPS[0];
  }

  var badgeHandle = 0;

  function flashZoomBadge(paneLabel, percent) {
    els.zoomBadge.textContent = paneLabel + ' ' + percent + '%';
    els.zoomBadge.classList.add('is-visible');

    if (badgeHandle) { clearTimeout(badgeHandle); }
    badgeHandle = setTimeout(function () {
      els.zoomBadge.classList.remove('is-visible');
      badgeHandle = 0;
    }, 1100);
  }

  function applySourceZoom(percent, announce) {
    state.sourceZoom = percent;
    setEditorOptions({ fontSize: state.sourceFontBase * (percent / 100) });
    clampSourceSplit();
    if (announce) { flashZoomBadge('Source', percent); }
  }

  function applyPreviewZoom(percent, announce) {
    state.previewZoom = percent;
    document.documentElement.style.setProperty('--mq-preview-scale', String(percent / 100));
    state.lineMapDirty = true;
    if (announce) { flashZoomBadge('Preview', percent); }
  }

  /*
    Which family a font stack will actually be drawn in.

    A CSS stack is a list of wishes: the browser takes the first one the machine has. Nothing
    in the DOM reports which that was - getComputedStyle hands back the stack it was given,
    not the face that won - so the only way to know is to measure.

    Rendering the same string in "Family, monospace" and in bare "monospace" gives the same
    width when Family is missing, because both fall back to the same face. Three generics are
    tried because a real font can happen to match one of them; matching all three would be a
    coincidence too far.

    This is what lets the preferences dialog say "Using Consolas" when someone typed a font
    they do not have, rather than leaving them to wonder why nothing changed.
  */
  function fontAvailable(family) {
    if (GENERIC_FAMILIES.indexOf(family.toLowerCase()) !== -1) { return true; }

    var probe = 'mmmmmmmmmmlliWWWij0O';
    var canvas = fontAvailable.canvas || (fontAvailable.canvas = document.createElement('canvas'));
    var ctx = canvas.getContext('2d');

    for (var i = 0; i < FONT_BASELINES.length; i++) {
      var generic = FONT_BASELINES[i];

      ctx.font = '72px ' + generic;
      var fallbackWidth = ctx.measureText(probe).width;

      ctx.font = '72px "' + family + '", ' + generic;

      if (ctx.measureText(probe).width !== fallbackWidth) { return true; }
    }

    return false;
  }

  var GENERIC_FAMILIES = ['monospace', 'sans-serif', 'serif', 'system-ui', 'cursive', 'fantasy'];
  var FONT_BASELINES = ['monospace', 'sans-serif', 'serif'];

  /* The first family in a stack that this machine can actually draw. */
  function resolveFont(stack) {
    var families = String(stack || '').split(',');

    for (var i = 0; i < families.length; i++) {
      var family = families[i].trim().replace(/^["']|["']$/g, '');

      if (family && fontAvailable(family)) { return family; }
    }

    return '';
  }

  /*
    Tells the host which fonts the panes ended up in.

    Sent on startup and again after any preference change, because a change is exactly when
    the answer can move - and because the dialog that asks the question is open at the time.
  */
  function reportResolvedFonts() {
    var root = getComputedStyle(document.documentElement);

    post('fontsResolved', {
      sourceFont: resolveFont(root.getPropertyValue('--mq-font-mono')),
      previewFont: resolveFont(root.getPropertyValue('--mq-font-ui'))
    });
  }

  /*
    Writes a font-family custom property, or clears it when no font was chosen.

    Clearing rather than writing '' matters: app.css declares a stack of four faces so that a
    machine without Cascadia Code still gets something monospaced, and an empty declaration
    would shadow that stack rather than fall back to it.
  */
  function setFontProperty(root, name, family) {
    if (family) {
      root.style.setProperty(name, family);
    } else {
      root.style.removeProperty(name);
    }
  }

  function changeZoom(pane, direction) {
    var current = pane === 'Source' ? state.sourceZoom : state.previewZoom;
    var next = direction === 0 ? 100 : stepZoom(current, direction);

    if (next === current) { return; }

    if (pane === 'Source') { applySourceZoom(next, true); } else { applyPreviewZoom(next, true); }
    post('zoomChanged', { pane: pane, percent: next });
  }

  /// Steps both panes together, each from its own current value.
  function changeZoomBoth(direction) {
    var source = direction === 0 ? 100 : stepZoom(state.sourceZoom, direction);
    var preview = direction === 0 ? 100 : stepZoom(state.previewZoom, direction);

    if (source === state.sourceZoom && preview === state.previewZoom) { return; }

    applySourceZoom(source, false);
    applyPreviewZoom(preview, false);
    flashZoomBadge('Both panes', preview);

    post('zoomChanged', { pane: 'Source', percent: source });
    post('zoomChanged', { pane: 'Preview', percent: preview });
  }

  /*
    Right-click in either pane, reported to the host so it can put a native menu up.

    Neither pane draws a menu of its own any more - Monaco's is off and so is Chromium's -
    so this is the only thing standing between a right-click and nothing happening at all.

    What was under the pointer goes with the message: the host builds the menu from it and
    never asks the page anything afterwards, which would race with the next keystroke.
    Coordinates are viewport pixels, which is what the host wants, and neither pane's zoom
    disturbs them: the source pane zooms by font size and the preview by scaling its own
    content, so the pointer stays where it was relative to the WebView.
  */
  function paneHasSelection(pane) {
    if (pane === 'Source') {
      var selection = state.editor && state.editor.getSelection();
      return !!selection && !selection.isEmpty();
    }

    var dom = window.getSelection();
    if (!dom || dom.isCollapsed || dom.rangeCount === 0) { return false; }

    // A selection made in the source pane is not the preview's to copy.
    return els.preview.contains(dom.getRangeAt(0).commonAncestorContainer);
  }

  function absoluteUrl(value) {
    if (!value) { return ''; }
    return isAbsolute(value) ? value : (state.documentBaseUrl + value.replace(/^\.\//, ''));
  }

  /*
    Ctrl+V with a picture on the clipboard.

    Capture phase, on the document, and both halves of that are load-bearing. Monaco calls
    preventDefault on paste but never stopPropagation, so a bubble listener would fire - but it
    would fire after Monaco had already acted. Capture runs first, so when this claims the event
    Monaco never sees it and a double paste is impossible by construction rather than by
    sequencing. Listening on the document rather than the editor is what lets the preview pane be
    answered at all, since it has no Monaco keybinding context.

    The predicate is the dangerous part of this feature and is deliberately small enough to read
    and believe. Swallowing an ordinary text paste would be a regression to the most-used
    keystroke in the app, so the event is claimed only when there is no text to paste and there
    is an image to paste instead. Everything else falls through untouched.

    The bytes are not taken from here. clipboardData would give Chromium's re-encode of the DIB,
    would need base64 and several copies of a multi-megabyte screenshot to cross the bridge, and
    cannot see a copied file's path at all. The host re-reads the Windows clipboard instead,
    which costs nothing and keeps an Explorer copy byte-exact.
  */
  function wireImagePaste() {
    document.addEventListener('paste', function (e) {
      var data = e.clipboardData;
      if (!data) { return; }

      // Monaco's own Find and Replace boxes are inputs, and pasting into one is about that box.
      var target = e.target;
      if (target && target.closest && target.closest('.monaco-inputbox, input, textarea')) { return; }

      var plain = data.getData('text/plain');

      /*
        Spreadsheet cells, with "Paste spreadsheet cells as a table" on. Only a guess here - two
        or more lines and a tab in the first - so the host reads the clipboard and decides, and
        pastes the text as it is when the cells are not a grid. Never inside a table or a code
        block, where a table would be the wrong thing to make.
      */
      if (plain && state.pasteTabularAsTable && looksLikeCells(plain)
        && focusedEditor() && !editorIsReadOnly() && !caretInCodeOrTable()) {
        e.preventDefault();
        e.stopPropagation();
        post('command', { name: 'pasteTabular' });
        return;
      }

      if (plain) { return; }

      var items = data.items || [];
      var hasImage = false;

      for (var i = 0; i < items.length; i++) {
        if (items[i].kind === 'file' && /^image\//.test(items[i].type || '')) { hasImage = true; break; }
      }

      // A copied file arrives as Files with no items in some Chromium paths, so the coarser
      // signal is the fallback rather than the primary test.
      if (!hasImage && data.types && data.types.indexOf && data.types.indexOf('Files') >= 0) {
        hasImage = true;
      }

      if (!hasImage) { return; }

      e.preventDefault();
      e.stopPropagation();

      // Pasting over the preview does not silently switch what is on screen. The menu item
      // still does, because there the user asked for a paste rather than pressing a key over a
      // surface that only reads. Asking the editor whether it has the keyboard is the reliable
      // test: view mode alone would miss a click into the preview while both panes are up.
      if (!focusedEditor()) {
        post('command', { name: 'imagePasteNeedsSource' });
        return;
      }

      post('imagePaste', {});
    }, true);
  }

  function wirePaneContextMenus() {
    wireContextMenu(els.sourcePane, 'Source');
    wireContextMenu(els.previewPane, 'Preview');

    function wireContextMenu(element, pane) {
      element.addEventListener('contextmenu', function (e) {
        // Chromium is already told not to draw a menu, but a page that leaves the default
        // action in place also leaves a caret-moving side effect behind on some elements.
        e.preventDefault();

        // The half under the pointer is the one the menu's commands act on, so it becomes the
        // active half first. Monaco usually focuses it on the press already; this covers a
        // right-click that did not.
        if (pane === 'Source') {
          var half = editorAtPoint(e.clientX, e.clientY);
          if (half && half !== state.editor) { half.focus(); }
        }

        var anchor = e.target.closest ? e.target.closest('a[href]') : null;
        var image = e.target.closest ? e.target.closest('img[src]') : null;
        var openable = pane === 'Preview' ? openablePicture(e.target) : null;
        var href = anchor ? anchor.getAttribute('href') : '';

        var spelling = spellingAt(pane, e.clientX, e.clientY);
        var deadLink = linkFindingAt(pane, e.clientX, e.clientY);

        // A rendered diagram under the pointer, which the host answers with a menu about
        // that diagram. One that failed to parse has no SVG and gets nothing, the same
        // test double-click makes before opening a window on it.
        var diagram = e.target.closest ? e.target.closest('pre.mermaid[data-mq-diagram]') : null;
        var diagramSvg = diagram ? diagram.querySelector('svg') : null;

        // A table in the preview, by the source line of its header as the preview drew it: the
        // host copies it from the text that drawing came from. Copying only reads, so it is
        // offered here; nothing on this menu writes.
        var table = pane === 'Preview' && e.target.closest ? e.target.closest('table[data-src-line]') : null;

        post('contextMenu', {
          pane: pane,
          x: Math.round(e.clientX),
          y: Math.round(e.clientY),
          hasSelection: paneHasSelection(pane),

          // Empty when the pointer was not on a diagram, the same convention the word and
          // the link kind below use for their own blocks.
          diagramHash: diagramSvg ? diagram.getAttribute('data-mq-diagram') : '',
          diagramSvg: diagramSvg ? diagramSvg.outerHTML : '',
          diagramOutputSvg: diagramSvg ? outputSvgOf(diagram).outerHTML : '',
          // Where it sits in the document, which is what names the window it opens in. Only
          // the two Open items need it; the copies work from the markup alone.
          diagramIndex: diagramSvg ? Number(diagram.getAttribute('data-mq-index')) : 0,
          // A link to a heading in this same document is not worth a Copy Link item:
          // there is no address to paste anywhere.
          linkUrl: href.charAt(0) === '#' ? '' : absoluteUrl(href),
          imageUrl: image ? absoluteUrl(image.getAttribute('src')) : '',
          // The same picture, as loaded, when it can open in a window of its own - what the
          // Open Image items need. Empty on a linked, blocked or unloaded picture.
          openableImage: openable ? (openable.currentSrc || openable.src) : '',
          tableLine: table ? Number(table.getAttribute('data-src-line')) : -1,

          // What Select in Source goes to: the selection, or the block under the pointer.
          place: pane === 'Preview' ? previewPlace(e.target, e.clientY) : null,

          // Empty when the pointer was not over a misspelling, which is how the host decides
          // whether to offer suggestions at all. Zero-based, like every other position the
          // host is given.
          word: spelling ? spelling.word : '',
          wordLine: spelling ? spelling.line : -1,
          wordStart: spelling ? spelling.start : -1,
          wordEnd: spelling ? spelling.end : -1,
          wordRepeated: !!(spelling && spelling.repeated),

          // Empty kind when the pointer was not over a dead link, matching how an empty word
          // says the same about a misspelling.
          linkKind: deadLink ? deadLink.kind : '',
          linkTarget: deadLink ? deadLink.url : '',
          linkLine: deadLink ? deadLink.line : -1,
          linkStart: deadLink ? deadLink.start : -1,
          linkEnd: deadLink ? deadLink.end : -1,

          // The source line under the pointer, zero-based, or -1 off the text or in the
          // preview. The host reads the diagram around it for the Diagram Layout submenu.
          sourceLine: sourceLineAt(pane, e.clientX, e.clientY)
        });
      });
    }
  }

  /*
    Where in the source the preview's selection came from, or failing one the block under the
    pointer. The host does the searching; this says which blocks, and what text was in them.

    Read as the menu opens, like everything else the menu is about: by the time an item is
    clicked the selection may be gone.
  */
  function previewPlace(target, clientY) {
    var selected = paneHasSelection('Preview') ? selectedSpots() : null;
    if (selected) { return { selection: true, first: selected.first, last: selected.last }; }

    var at = sourceBlockOf(target) || blockAbove(clientY);
    if (!at) { return null; }

    var spot = spotIn(at, null, 0, null, 0);
    return { selection: false, first: spot, last: spot };
  }

  /*
    The block a node came from, or null. Raw HTML has no line of its own; the empty marker the
    renderer puts in front of it does, so the last marker before the node answers for it.
  */
  function sourceBlockOf(node) {
    var block = commentBlockOf(node);
    var markers = (block || els.preview).querySelectorAll('.mq-src-marker');
    var chosen = null;

    for (var i = 0; i < markers.length; i++) {
      if (!(markers[i].compareDocumentPosition(node) & Node.DOCUMENT_POSITION_FOLLOWING)) { break; }
      chosen = markers[i];
    }

    return chosen && node !== els.preview && els.preview.contains(node) ? chosen : block;
  }

  /// The last block starting at or above a height: a click in the space between two, or below all.
  function blockAbove(clientY) {
    var nodes = els.preview.querySelectorAll('[data-src-line]');
    var chosen = null;

    for (var i = 0; i < nodes.length; i++) {
      if (nodes[i].getBoundingClientRect().top <= clientY) { chosen = nodes[i]; }
    }

    return chosen || nodes[0] || null;
  }

  /*
    Both ends of the selection, or null when it holds no text - a picture alone.

    Worked out from the text nodes it covers rather than from its own two ends, which can sit
    outside every block (Select All) or at the start of the block after the last one selected (a
    triple-click).
  */
  function selectedSpots() {
    var range = window.getSelection().getRangeAt(0);
    var root = range.commonAncestorContainer;
    if (root.nodeType !== 1) { root = root.parentNode; }

    var walker = document.createTreeWalker(root, NodeFilter.SHOW_TEXT);
    var first = null;
    var last = null;

    // Where the selection leaves the first block. Not simply that block's end: a list item holds
    // its nested items too, and their words are on lines of their own.
    var leaves = null;
    var inFirst = true;

    for (var node = walker.nextNode(); node; node = walker.nextNode()) {
      if (!range.intersectsNode(node)) { continue; }

      var from = node === range.startContainer ? range.startOffset : 0;
      var to = node === range.endContainer ? range.endOffset : node.nodeValue.length;

      if (!/\S/.test(node.nodeValue.slice(from, to))) { continue; }
      if (node.parentElement.closest(COMMENT_SKIP + ', button, svg')) { continue; }

      if (!first) { first = { node: node, offset: from }; }
      last = { node: node, offset: to };

      inFirst = inFirst && commentBlockOf(node) === commentBlockOf(first.node);
      if (inFirst) { leaves = last; }
    }

    if (!first) { return null; }

    var firstBlock = sourceBlockOf(first.node);
    var lastBlock = sourceBlockOf(last.node);
    if (!firstBlock || !lastBlock) { return null; }

    if (firstBlock === lastBlock) {
      var only = spotIn(firstBlock, first.node, first.offset, last.node, last.offset);
      return { first: only, last: only };
    }

    return {
      first: spotIn(firstBlock, first.node, first.offset, leaves.node, leaves.offset),
      last: spotIn(lastBlock, null, 0, last.node, last.offset)
    };
  }

  /// One block's part of a selection. A null node at either end means that end of the block.
  function spotIn(block, startNode, startOffset, endNode, endOffset) {
    var line = Number(block.getAttribute('data-src-line'));
    var cell = block.closest('td, th');
    var spot = {
      line: line,
      nextLine: nextBlockLine(line),
      cell: cell ? cell.cellIndex : -1,
      code: block.tagName === 'CODE',
      before: '',
      quote: '',
      after: ''
    };

    if (!startNode && !endNode) { return spot; }

    var part = document.createRange();
    part.selectNodeContents(block);
    if (startNode) { part.setStart(startNode, startOffset); }
    if (endNode) { part.setEnd(endNode, endOffset); }

    // An equation's text is its drawing's, not its source's, so there is nothing to look for.
    var drawn = block.closest('.katex, .math') ? [block] : block.querySelectorAll('.katex');
    for (var i = 0; i < drawn.length; i++) {
      if (part.intersectsNode(drawn[i])) { return spot; }
    }

    var text = commentBlockText(block);
    var start = startNode ? commentOffset(block, startNode, startOffset) : 0;
    var end = endNode ? commentOffset(block, endNode, endOffset) : text.length;

    spot.before = text.slice(0, start);
    spot.quote = text.slice(start, end);

    // The rest of the block's own words, stopping at a list nested inside it: the host counts
    // repeats, and those words are on other lines.
    var nodes = commentTextNodes(block);
    var own = 0;
    for (var j = 0; j < nodes.length && commentBlockOf(nodes[j]) === block; j++) { own += nodes[j].nodeValue.length; }

    spot.after = text.slice(end, Math.max(end, own));
    return spot;
  }

  /// The nearest source line below one that starts a block, or -1: where that one's lines stop.
  function nextBlockLine(line) {
    var nodes = els.preview.querySelectorAll('[data-src-line]');
    var next = -1;

    for (var i = 0; i < nodes.length; i++) {
      var other = Number(nodes[i].getAttribute('data-src-line'));
      if (other > line && (next < 0 || other < next)) { next = other; }
    }

    return next;
  }

  /*
    The zero-based source line under the pointer, or -1.

    The pointer rather than the caret, as the spelling block below uses: a right-click on a
    diagram the caret is not in is a question about that diagram.
  */
  function sourceLineAt(pane, clientX, clientY) {
    var editor = pane === 'Source' ? editorAtPoint(clientX, clientY) : null;
    if (!editor) { return -1; }

    var target = editor.getTargetAtClientPoint(clientX, clientY);

    return target && target.position ? target.position.lineNumber - 1 : -1;
  }

  /*
    The misspelling under the pointer, or null.

    Asks the marker rather than the model's own getWordAtPosition. The marker is the range the
    analyzer produced, so the word offered for replacement is exactly the one that was flagged -
    there is no chance of Monaco's word separators disagreeing with the masker about where a
    word begins, which they would for a hyphenated or apostrophised one.

    Only the source pane has markers; the preview is HTML.
  */
  function spellingAt(pane, clientX, clientY) {
    var editor = pane === 'Source' ? editorAtPoint(clientX, clientY) : null;
    if (!editor || !state.monaco) { return null; }

    var model = editor.getModel();
    if (!model) { return null; }

    var target = editor.getTargetAtClientPoint(clientX, clientY);
    if (!target || !target.position) { return null; }

    return spellingAtPosition(model, target.position);
  }

  /*
    The misspelling covering one position, or null.

    Shared by the two ways of asking: a right-click, which has a point on screen, and Ctrl+.,
    which has the caret. Both end up here so both offer exactly the same word.
  */
  /*
    The dead link under the pointer, or null. The pointer half; linkFindingAtPosition is shared.
  */
  function linkFindingAt(pane, clientX, clientY) {
    var editor = pane === 'Source' ? editorAtPoint(clientX, clientY) : null;
    if (!editor || !state.monaco) { return null; }

    var model = editor.getModel();
    if (!model) { return null; }

    var target = editor.getTargetAtClientPoint(clientX, clientY);
    if (!target || !target.position) { return null; }

    return linkFindingAtPosition(model, target.position);
  }

  /*
    The dead link covering one position, or null.

    Two halves have to meet here. The decoration is authoritative about where the reference is,
    because it has moved with every edit since the check ran. The finding is authoritative about
    what is wrong and what the target was. They are matched by index: the ids in tab.linkInk came
    back from deltaDecorations in the order tab.linkFindings went in.

    Shared by the right-click, which has a point, and Ctrl+. which has the caret, so both offer
    exactly the same repair.
  */
  function linkFindingAtPosition(model, position) {
    var tab = state.tabs[state.activeTabId];
    if (!tab || !tab.linkInk || !tab.linkFindings) { return null; }

    var covering = model.getDecorationsInRange(new state.monaco.Range(
      position.lineNumber, position.column, position.lineNumber, position.column));

    for (var i = 0; i < covering.length; i++) {
      var className = (covering[i].options || {}).inlineClassName;

      // Every class this check draws has to be listed here, or the hover and the right-click go
      // dead on whichever one was forgotten - the decoration is still on screen, so the mark
      // looks fine and only stops answering.
      if (className !== 'mq-dead-link'
        && className !== 'mq-missing-alt'
        && className !== 'mq-unrenderable') { continue; }

      var slot = tab.linkInk.indexOf(covering[i].id);
      if (slot < 0 || slot >= tab.linkFindings.length) { continue; }

      var finding = tab.linkFindings[slot];
      var range = covering[i].range;

      return {
        url: finding.url,
        kind: finding.kind,

        // Carried so the hover can say it. The decoration used to hold its own hoverMessage,
        // but Monaco merges every source's contribution at a position in an order nothing here
        // controls - and a one-line message merged with a 320px thumbnail lands underneath it,
        // out of sight. One provider composing the whole hover is the only way to fix the order.
        message: finding.message || '',
        line: range.startLineNumber - 1,
        start: range.startColumn - 1,
        end: range.endColumn - 1,
        range: range
      };
    }

    return null;
  }

  function spellingAtPosition(model, position) {
    // An empty range at the position: what comes back is every decoration covering that spot.
    var covering = model.getDecorationsInRange(new state.monaco.Range(
      position.lineNumber, position.column, position.lineNumber, position.column));

    for (var i = 0; i < covering.length; i++) {
      var options = covering[i].options || {};
      var className = options.inlineClassName;

      // Ours, and not the selection ink or anything Monaco put there itself.
      if (className !== 'mq-misspelled' && className !== 'mq-repeated-word') { continue; }

      var range = covering[i].range;

      return {
        word: model.getValueInRange(range),
        line: range.startLineNumber - 1,
        start: range.startColumn - 1,
        end: range.endColumn - 1,
        // Which class it wears is what tells a repeated word from a misspelling: one is
        // replaced, the other is deleted.
        repeated: className === 'mq-repeated-word'
      };
    }

    return null;
  }

  /*
    Ctrl+. - the corrections, without the mouse.

    It raises the same WinUI menu a right-click does, at the caret instead of at the pointer,
    rather than going through Monaco's own quick-fix list. One menu, one set of items, one place
    that decides how they look - the same reason both panes report their right-click to the host
    instead of drawing a menu of their own. It also keeps the lightbulb and the "no quick fixes"
    line out of the editor, neither of which was wanted.

    Two kinds of thing can be under the caret and both are answered here: a misspelling, and a
    link that leads nowhere. They are drawn the same way, for the same reasons, and a reader who
    has learned that Ctrl+. fixes the squiggle should not have to know which sort it is.

    Silent when the caret is on neither. There is nothing to offer, and a menu saying so is the
    sort of box that has to be dismissed for no reason.
  */
  /*
    Insert Reference from the keyboard (Ctrl+R) or the Insert menu: the host's heading picker
    goes up just below the caret, the way the fix menu above does on Ctrl+. - a right-click
    brings its own point, these two do not. Whether text is selected travels with it, since that
    decides whether the picker offers Name and Number or says the selection becomes the link.

    Silent in Preview view, where there is no caret on screen to put anything at. The host makes
    the rest of the decision - a read-only tab, a document with no headings - because it owns
    those facts.
  */
  /*
    Edit > Copy Table As, as a list at the caret: Ctrl+Shift+Alt+C. The host shows the list and
    decides whether the caret is in a table, as it does for the menus; this side only knows
    where the caret is on screen. Silent in Preview view, where there is no caret to put it at.
  */
  function requestTableCopyAtCaret() {
    var editor = state.editor;
    var model = editor && editor.getModel();

    if (!model || state.viewMode === 'Preview') { return; }

    var position = editor.getPosition();
    var visible = position && editor.getScrolledVisiblePosition(position);

    if (!visible) { return; }

    var host = editor.getDomNode().getBoundingClientRect();

    post('tableCopyRequested', {
      x: Math.round(host.left + visible.left),
      y: Math.round(host.top + visible.top + visible.height)
    });
  }

  function requestReferenceAtCaret() {
    var editor = state.editor;
    var model = editor && editor.getModel();

    if (!model || state.viewMode === 'Preview') { return; }

    var position = editor.getPosition();
    var visible = position && editor.getScrolledVisiblePosition(position);

    if (!visible) { return; }

    var host = editor.getDomNode().getBoundingClientRect();

    post('referenceRequested', {
      x: Math.round(host.left + visible.left),
      y: Math.round(host.top + visible.top + visible.height),
      hasSelection: paneHasSelection('Source')
    });
  }

  function openFixMenuAtCaret() {
    var editor = state.editor;
    var model = editor && editor.getModel();

    if (!model || !state.monaco) { return; }

    var position = editor.getPosition();

    if (!position) { return; }

    var spelling = spellingAtPosition(model, position);
    var deadLink = linkFindingAtPosition(model, position);

    // Missing alt text is marked but has nothing to offer: no other file it might have meant,
    // and no command that writes a description. It does not count towards opening the menu.
    var repairable = deadLink && deadLink.kind !== 'MissingAltText';

    // Silent unless the caret is actually on something with a repair to offer. A menu that
    // opens to say it has nothing is a box to dismiss for no reason.
    if (!spelling && !repairable) { return; }

    // Where that character actually is on screen. The menu wants the WebView's own coordinates,
    // which is what a pointer event would have given it, so the editor's own offset goes back on.
    var visible = editor.getScrolledVisiblePosition(position);

    if (!visible) { return; }

    var host = editor.getDomNode().getBoundingClientRect();

    post('contextMenu', {
      pane: 'Source',
      x: Math.round(host.left + visible.left),

      // Below the line rather than on it, so the menu does not cover the word it is about.
      y: Math.round(host.top + visible.top + visible.height),
      hasSelection: paneHasSelection('Source'),
      linkUrl: '',
      imageUrl: '',
      word: spelling ? spelling.word : '',
      wordLine: spelling ? spelling.line : -1,
      wordStart: spelling ? spelling.start : -1,
      wordEnd: spelling ? spelling.end : -1,
      wordRepeated: !!(spelling && spelling.repeated),
      linkKind: deadLink ? deadLink.kind : '',
      linkTarget: deadLink ? deadLink.url : '',
      linkLine: deadLink ? deadLink.line : -1,
      linkStart: deadLink ? deadLink.start : -1,
      linkEnd: deadLink ? deadLink.end : -1
    });
  }

  function wireCtrlWheelZoom(element, pane) {
    element.addEventListener('wheel', function (e) {
      if (!e.ctrlKey) { return; }

      e.preventDefault();
      e.stopPropagation();

      var direction = e.deltaY < 0 ? 1 : -1;

      // Ctrl+Shift+wheel moves both panes, so a side-by-side reading stays balanced.
      if (e.shiftKey) { changeZoomBoth(direction); } else { changeZoom(pane, direction); }
    }, { passive: false, capture: true });
  }

  // --------------------------------------------------------------- line map

  // Maps zero-based markdown line -> vertical offset inside the preview scroller.
  // Only the outermost element for a given line is kept, and the list is strictly
  // increasing in both line and offset so a binary search stays valid.
  function buildLineMap() {
    var nodes = els.preview.querySelectorAll('[data-src-line]');
    var map = [];
    var lastLine = -1;
    var lastTop = -1;

    for (var i = 0; i < nodes.length; i++) {
      var node = nodes[i];
      var line = parseInt(node.getAttribute('data-src-line'), 10);

      if (!isFinite(line) || line <= lastLine) { continue; }

      var top = node.offsetTop;
      if (top < lastTop) { continue; }

      // The node itself as well as its position. A pane laid out again has moved every top
      // in the map, and the element is the thing that has not moved: it is still the same
      // paragraph whatever the width. See capturePreviewAnchor.
      map.push({ line: line, top: top, node: node });
      lastLine = line;
      lastTop = top;
    }

    state.lineMap = map;
    state.lineMapDirty = false;
    return map;
  }

  function lineMap() {
    if (state.lineMapDirty || state.lineMap.length === 0) { return buildLineMap(); }
    return state.lineMap;
  }

  function interpolate(map, key, fromKey, toKey) {
    if (map.length === 0) { return 0; }
    if (key <= map[0][fromKey]) { return map[0][toKey]; }

    var last = map[map.length - 1];
    if (key >= last[fromKey]) { return last[toKey]; }

    var lo = 0;
    var hi = map.length - 1;

    while (lo < hi - 1) {
      var mid = (lo + hi) >> 1;
      if (map[mid][fromKey] <= key) { lo = mid; } else { hi = mid; }
    }

    var a = map[lo];
    var b = map[hi];
    var span = b[fromKey] - a[fromKey];
    var t = span > 0 ? (key - a[fromKey]) / span : 0;

    return a[toKey] + t * (b[toKey] - a[toKey]);
  }

  // ------------------------------------------------------------ scroll sync

  // Fractional zero-based line at a vertical offset into the editor's content.
  function editorLineAt(offset) {
    var editor = state.editor;
    if (!editor) { return 0; }

    var model = editor.getModel();
    if (!model) { return 0; }

    var lineCount = model.getLineCount();
    var lo = 1;
    var hi = lineCount;

    while (lo < hi) {
      var mid = (lo + hi + 1) >> 1;
      if (editor.getTopForLineNumber(mid) <= offset) { lo = mid; } else { hi = mid - 1; }
    }

    var top = editor.getTopForLineNumber(lo);
    var nextTop = lo < lineCount ? editor.getTopForLineNumber(lo + 1) : top + 1;
    var fraction = nextTop > top ? (offset - top) / (nextTop - top) : 0;

    return (lo - 1) + clamp(fraction, 0, 1);
  }

  // The inverse: the vertical offset of a fractional zero-based line.
  function editorOffsetOf(line) {
    var editor = state.editor;
    var lineCount = editor.getModel().getLineCount();
    var lineNumber = clamp(Math.floor(line) + 1, 1, lineCount);
    var top = editor.getTopForLineNumber(lineNumber);
    var next = editor.getTopForLineNumber(Math.min(lineNumber + 1, lineCount));

    return top + (next - top) * (line - Math.floor(line));
  }

  /*
    Where a pane sits when the document has been read to its end.

    Not the pane's maximum scroll position, on either side. The editor keeps a cushion below its
    last line and the preview has 60vh of bottom padding; both are empty space below the
    document, reachable with a wheel but never with a caret, which cannot go past the end of the
    model. The end that matters for synchronization is the last line resting on the bottom edge
    of the viewport, because that is exactly where arrowing down to the last line leaves the
    editor - and so where the preview has to be for the two to agree.
  */
  function editorEndScrollTop() {
    var editor = state.editor;
    var model = editor && editor.getModel();
    if (!model) { return 0; }

    var height = editor.getLayoutInfo().height;

    return Math.max(0, editor.getBottomForLineNumber(model.getLineCount()) - height);
  }

  function editorMaxScrollTop() {
    var editor = state.editor;
    if (!editor) { return 0; }

    return Math.max(0, editor.getScrollHeight() - editor.getLayoutInfo().height);
  }

  function previewMaxScrollTop() {
    var pane = els.previewPane;

    return Math.max(0, pane.scrollHeight - pane.clientHeight);
  }

  function setPreviewScrollTop(target) {
    els.previewPane.scrollTop = clamp(target, 0, previewMaxScrollTop());
  }

  /*
    A source line to the very top of the preview, whatever the caret is doing. What the callers
    that are not following the source pane want: the outline puts a heading at the top wherever
    in the document it is, and a re-render restores the line the preview was already showing.
  */
  function scrollPreviewToLine(line) {
    var map = lineMap();
    if (map.length === 0) { return; }

    setPreviewScrollTop(interpolate(map, line, 'line', 'top'));
  }

  function previewTopLine() {
    var map = lineMap();
    if (map.length === 0) { return 0; }
    return interpolate(map, els.previewPane.scrollTop, 'top', 'line');
  }

  /*
    Where the preview is, in terms that survive the pane being laid out again.

    scrollTop counts pixels into one particular layout, and the pane does not keep that
    layout. A paragraph that wrapped over four lines beside the source takes three across the
    whole window, so everything below it moves up while the number stays where it was: swap
    split view for preview view and the pane has not scrolled, but the document above the
    fold got shorter, and what was at the top is now above it. A heading the outline lifted
    to the top is where that shows worst, because it is the one place the user asked for
    exactly.

    The block at the top of the viewport is what the reflow cannot move - whatever the width,
    it is still the same paragraph - so the position is remembered as that block and the
    distance the pane has been scrolled past its top. Zero for a heading the outline put
    there, part of a line for anyone who arrived with the wheel, and put back by measuring
    the block again once the new layout has settled.

    Held from the preview's own scroll handler rather than read at each reflow, because a
    window resize is only announced after the fact: by the time anything hears about it the
    old layout is gone and there is nothing left to measure.
  */
  var previewAnchor = null;

  function capturePreviewAnchor() {
    // A pane the view mode has hidden measures zero for everything, and its scrollTop is
    // whatever the browser did to it on the way out. Neither is a position worth keeping,
    // and the one from before it was hidden still is - which is what brings a preview back
    // where it was after a trip through source-only view.
    if (els.previewPane.clientHeight === 0) { return; }

    var map = lineMap();
    if (map.length === 0) { previewAnchor = null; return; }

    var scrollTop = els.previewPane.scrollTop;

    // The last block starting at or above the fold: the one the top of the pane is inside.
    // Nested blocks share a top - a list and its first item - and the later of the two is
    // the finer grained, which is what stops a screenful in the middle of a long list
    // anchoring to the line the list began on.
    var lo = 0;
    var hi = map.length - 1;

    while (lo < hi) {
      var mid = (lo + hi + 1) >> 1;
      if (map[mid].top <= scrollTop) { lo = mid; } else { hi = mid - 1; }
    }

    // The offset goes negative above the first block, where the article's own top padding is
    // on screen. Kept rather than clamped, so a document being read from the beginning is
    // put back at the beginning and not one padding short of it.
    previewAnchor = {
      node: map[lo].node,
      line: map[lo].line,
      height: map[lo].node ? map[lo].node.offsetHeight : 0,
      offset: scrollTop - map[lo].top
    };
  }

  function restorePreviewAnchor() {
    if (!previewAnchor || els.previewPane.clientHeight === 0) { return; }

    /*
      Measured off the node while the article still holds it, which is exact and costs one
      layout read - no interpolation, so a tall figure at the fold lands where it is rather
      than where the two mapped lines either side of it suggest.

      A re-render replaces every element in the article, and a node detached from the
      document measures zero wherever it really went, which would send the pane to the top.
      So the line it was built from is carried beside it, and the map the new DOM produced
      answers instead.
    */
    var node = previewAnchor.node && els.preview.contains(previewAnchor.node)
      ? previewAnchor.node
      : null;

    var top = node !== null
      ? node.offsetTop
      : interpolate(lineMap(), previewAnchor.line, 'line', 'top');

    /*
      The distance past the top of that block, scaled by what the reflow did to the block.

      A paragraph that was four wrapped lines beside the source is three across the window, so
      the same pixel count lands further down it - far enough, on a tall block, to leave the
      paragraph altogether and land in the next one, which is the one thing remembering the
      block was meant to prevent. What the reader sees is the fraction through the block, so
      the fraction is what is kept.

      Positive offsets only: it goes negative above the first block, where what is on screen
      is the article's own top padding rather than any part of the block.
    */
    var offset = previewAnchor.offset;

    if (node !== null && offset > 0 && previewAnchor.height > 0) {
      offset *= node.offsetHeight / previewAnchor.height;
    }

    // Owned by the source for the reason every other programmatic preview scroll is: this is
    // the pane being put back, not the user moving it, and the editor must not be dragged
    // along behind it.
    beginSync('source');
    setPreviewScrollTop(top + offset);
  }

  /*
    Puts the panes back after something changed the shape they are laid out in - a view mode,
    the splitter, the window, a zoom step, an image that finished decoding.

    Which rule applies is the question the scroll sync answers everywhere else. A mode change
    has already read the position off whichever pane knew it and left that answer standing, and
    it wins for the two frames it is held. Otherwise: while the panes are tied together the
    editor is the stable side and places the preview, and the anchor is consulted only where
    nothing else will, which is the preview on its own or a split with sync switched off.
  */
  function reanchorPreview() {
    if (pendingModeSwitch !== null) { applyModeSwitch(pendingModeSwitch); return; }

    // Following scrolling, the preview's own place is what is kept: a reflow is not the
    // source moving, and placing it afresh would throw away the nudge that last moved it.
    // Every keystroke that changes the article's height comes through here.
    if (followsScrolling()) {
      restorePreviewAnchor();
      keepCaretInPreview();
    } else if (state.scrollSync && state.viewMode === 'SideBySide') {
      syncEditorToPreview();
    } else {
      restorePreviewAnchor();
    }
  }

  /*
    What the two panes are lined up on: a source line, and how far down its pane it sits.

    Not the top line. Lining up the tops guarantees only the top row of each pane, and every row
    below it drifts by the difference in height between the two panes over that stretch. The
    source wraps where the preview does not, the preview grows a table where the source has a
    few lines of pipes, and a file hard-wrapped a little wider than the source pane runs nearly
    twice as tall in the source as in the preview - so the line being edited three-quarters of
    the way down the source can sit a quarter of a pane higher in the preview, or off the top of
    it altogether.

    So the anchor is the place the reader is looking. The caret, wherever it is on screen: its
    line goes at the same height in the preview as it has in the source, which is the one row
    that has to agree while typing. With the caret scrolled away, a reading line a third of the
    way down both panes, which keeps the drift smallest where the reading is actually done.

    A document shorter than its pane never scrolls, and its preview can still run to many
    screens, because eleven images are eleven lines of markdown. The caret is always on screen
    there, so it is always the anchor, and the preview follows it with no rule of its own.
  */
  var READING_FRACTION = 1 / 3;

  /*
    How far past the edge of its pane the caret goes before the reading line has fully taken
    over, as a fraction of the pane.

    The caret and the reading line disagree by exactly the drift the anchor exists to hide, so
    switching from one to the other the moment the caret left the pane would move the preview
    by that much in a single frame. Over this band the one hands over to the other. It lies
    outside the pane and not inside it, because inside is where the caret spends its time:
    arrowing down a long document leaves the caret on the bottom row, and that row is still the
    one being edited.
  */
  var CARET_HANDOFF = 0.25;

  /*
    Where the reading line sits in a pane scrolled this far.

    A third of the way down, except near the start of the document: there it rises to meet the
    top, reaching it at the top, so that a document read from its beginning shows its beginning
    in both panes. A third of the way down at the top would leave everything above the third
    line of a preview taller than its source hanging above the fold.
  */
  function readingFraction(scrollTop, height) {
    return height > 0 ? clamp(scrollTop / height, 0, READING_FRACTION) : 0;
  }

  /*
    How far a pane's placement has handed over to the other pane's bottom, 0 to 1, from where
    this pane is in its last screenful of scroll.

    The end's version of what readingFraction does at the start. Lined up a third of the way
    down, a preview that runs taller than its source over the last screen still had its last
    lines below the fold when the source ran out. And the two panes keep very different blanks
    below the last line - a five-line cushion in the source against 60vh of padding in the
    preview - so even with the end of the document in both, the preview's scroll bar stopped
    well short of the bottom, which looked like a bug. So over the last screenful, the other
    pane's placement slides toward its bottom, reaching it exactly when this pane
    reaches its own: both scroll bars finish together, whichever pane is scrolled.

    Spread over a screenful rather than spent in the source's cushion alone, so the preview
    never leaps through its padding on the last notch of the wheel. The screenful is the pane's
    height, or the whole scroll when there is less, so a document barely taller than its pane
    starts at the top in both and ends at the bottom in both.

    Weighted by how much the source scrolls, so that wheeling the cushion below a source that
    fits its pane does not drag the other pane through its whole length: there the caret is
    the anchor, and it has not moved.
  */
  function endPull(scrollTop, max, height, weight) {
    var span = Math.min(height, max);
    return span > 0 ? weight * clamp(1 - (max - scrollTop) / span, 0, 1) : 0;
  }

  /*
    Moves a pane's placement toward its bottom by endPull's share, so the two scroll bars
    finish together.

    The caret is pulled as well as the reading line. Pulling only the reading line left the
    case where the caret was on screen - the usual one, after clicking into the text - lined
    up on the caret alone, and a preview that ran taller than its source below the caret still
    had its last lines out of sight with the source at its bottom.

    The one limit: while the caret has a say, the pull stops where the caret's line would go
    above the top of the pane, less a margin. An earlier design eased the whole preview toward
    its end and, with a source much taller than its preview over the last screenful, pulled the
    block being edited off the top. Near the end of a document the caret is near the bottom of
    the pane, so the limit seldom binds, and when it does the caret is what the reader is
    looking at.
  */
  var CARET_KEEP_IN_VIEW = 0.1;

  function pullToBottom(target, max, pull, caretTop, caretSay, height) {
    var pulled = target + (max - target) * pull;

    if (caretSay > 0 && pulled > target) {
      pulled = Math.max(target, Math.min(pulled, caretTop - CARET_KEEP_IN_VIEW * height));
    }

    return pulled;
  }

  // How much the source scrolls, as a fraction of its pane: endPull's weight.
  function sourceScrollWeight() {
    var editor = state.editor;
    var height = editor ? editor.getLayoutInfo().height : 0;

    return height > 0 ? clamp(editorEndScrollTop() / height, 0, 1) : 1;
  }

  // How much say the caret has, from its line's height as a fraction of its pane.
  function caretWeight(fraction) {
    if (fraction < 0) { return clamp(1 + fraction / CARET_HANDOFF, 0, 1); }
    if (fraction > 1) { return clamp(1 - (fraction - 1) / CARET_HANDOFF, 0, 1); }
    return 1;
  }

  function caretLine() {
    var position = state.editor ? state.editor.getPosition() : null;
    return position ? position.lineNumber - 1 : 0;
  }

  /*
    The editor's half of the sync, read off the editor and nothing else.

    Split from placing the preview because the two halves do not always happen at the same
    moment. A view mode change measures this while the old layout is still standing and applies
    it a frame later against the new one, by which time the editor may be hidden and measuring
    zero for everything. See captureModeSwitch.

    Both anchors are carried, with the caret's weight, rather than one line already chosen:
    they are two different lines, and what blends continuously between them is where each one
    puts the other pane.
  */
  function sourcePlacement() {
    var editor = state.editor;
    var model = editor && editor.getModel();

    // Between closing the last tab and opening the next there is no model to ask.
    if (!model) { return null; }

    var height = editor.getLayoutInfo().height;
    var scrollTop = editor.getScrollTop();
    var caret = caretLine();
    var caretFraction = height > 0 ? (editor.getTopForLineNumber(caret + 1) - scrollTop) / height : 0;
    var reading = readingFraction(scrollTop, height);

    // Following scrolling, the caret has no say in the placement at all: the preview is put
    // where the source's scroll position alone says, and keepCaretInPreview does the rest.
    // Read off the setting rather than followsScrolling, because a view mode change measures
    // this while the old view is still standing. previewPlacement does the same, so the two
    // stay each other's inverse.
    return {
      caretLine: caret,
      caretFraction: caretFraction,
      readingLine: editorLineAt(scrollTop + reading * height),
      readingFraction: reading,
      endPull: endPull(scrollTop, editorMaxScrollTop(), height, sourceScrollWeight()),
      weight: state.scrollFollow === 'Scrolling' ? 0 : caretWeight(caretFraction)
    };
  }

  /*
    Puts the preview under the line the source is showing, in whatever layout the preview is
    in now.

    Everything the editor contributes arrives in the placement; everything the preview
    contributes is measured here. That is what makes this safe to run a frame after the
    measurement, and idempotent across a reflow: run against two different layouts it gives the
    right answer for each, because a line does not change when a pane does, and neither does a
    fraction of the pane.

    At the end of the document the placement hands over to the preview's bottom (endPull), so
    the two scroll bars finish together, with the caret on screen or not. See pullToBottom for
    the one limit, which keeps the caret's line in view.
  */
  function placePreviewFromSource(placement) {
    if (placement === null) { scrollPreviewToLine(0); return; }

    var map = lineMap();
    if (map.length === 0) { return; }

    var height = els.previewPane.clientHeight;
    var atCaret = interpolate(map, placement.caretLine, 'line', 'top') - placement.caretFraction * height;
    var atReading = interpolate(map, placement.readingLine, 'line', 'top') - placement.readingFraction * height;
    var target = atReading + (atCaret - atReading) * placement.weight;

    setPreviewScrollTop(pullToBottom(
      target, previewMaxScrollTop(), placement.endPull,
      interpolate(map, placement.caretLine, 'line', 'top'), placement.weight, height));
  }

  function syncEditorToPreview() {
    if (!state.scrollSync || state.viewMode !== 'SideBySide') { return; }

    beginSync('source');
    placePreviewFromSource(sourcePlacement());

    // Here rather than at each caller, so every way of arriving gets it: a scroll, the replay
    // of one missed while the preview owned the sync, a bookmark whose line was already on
    // screen and so scrolled nothing, the setting being switched on.
    keepCaretInPreview();
  }

  /*
    The preview's second mode, chosen in Preferences: follow the source's scrolling rather than
    its caret.

    Following the caret places the preview on every caret move, so arrowing down a screen of
    text the source never scrolls still moves the preview a step for each line. Following
    scrolling leaves the caret out of the placement (sourcePlacement and previewPlacement both
    give it no weight), places the preview only when the source's top line moves, and in
    between moves it only as far as keepCaretInPreview must.

    What keeps that from jumping is which events recompute and which keep the preview's own
    place. A recompute throws away a nudge, so only a real source scroll, a tab being brought
    up and the setting arriving recompute; a re-render, a re-wrap, a picture decoding and every
    reflow put the preview back where it was and nudge. See reanchorPreview and the render's
    settle step.
  */
  function followsScrolling() {
    return state.scrollFollow === 'Scrolling' && state.scrollSync && state.viewMode === 'SideBySide';
  }

  /*
    The caret line's top and bottom in the preview.

    Between two mapped blocks a line interpolates to its share of the distance, which is what
    keeps a caret walking down a long code block or table in view rather than only its first
    line. Past the last mapped block there is nothing to interpolate towards, so the last block
    is shared out by its own height over the lines left in the document.
  */
  function previewSpanOfLine(map, line) {
    var last = map[map.length - 1];
    var model = state.editor.getModel();

    if (line >= last.line && last.node && model) {
      var lines = Math.max(1, model.getLineCount() - last.line);
      var share = last.node.offsetHeight / lines;
      var top = last.top + (line - last.line) * share;

      return { top: top, bottom: top + share };
    }

    return {
      top: interpolate(map, line, 'line', 'top'),
      bottom: interpolate(map, line + 1, 'line', 'top')
    };
  }

  /*
    Following scrolling: moves the preview the least it can to keep the caret's line between
    margins at the top and bottom of the pane, and not at all when it already is.

    It works from where the preview is, not from a placement worked out afresh. That is what
    lets the caret move back up after a nudge without the preview moving back with it, the way
    an editor scrolls only when the caret reaches its edge.

    Faded out over the same band beyond the source's edge as the caret's weight is (see
    caretWeight), rather than stopped at the edge: wheeling the source with the caret scrolled
    away must not pin the preview to a line nobody is looking at, and stopping all at once
    would jump the preview by whatever the nudge had been holding.
  */
  function keepCaretInPreview() {
    if (!followsScrolling()) { return; }

    var editor = state.editor;
    if (!editor || !editor.getModel()) { return; }

    var height = els.previewPane.clientHeight;
    var sourceHeight = editor.getLayoutInfo().height;
    if (height === 0 || sourceHeight <= 0) { return; }

    var map = lineMap();
    if (map.length === 0) { return; }

    var caret = caretLine();
    var say = caretWeight((editor.getTopForLineNumber(caret + 1) - editor.getScrollTop()) / sourceHeight);
    if (say === 0) { return; }

    var span = previewSpanOfLine(map, caret);
    var margin = CARET_KEEP_IN_VIEW * height;

    // A line taller than the room between the margins - a long wrapped paragraph, a diagram -
    // keeps its top in view, which is where reading it starts.
    var bottom = Math.min(Math.max(span.bottom, span.top), span.top + height - 2 * margin);

    var current = els.previewPane.scrollTop;
    var target = current;

    if (span.top - margin < current) {
      target = span.top - margin;
    } else if (bottom + margin > current + height) {
      target = bottom + margin - height;
    }

    var move = (target - current) * say;
    if (Math.abs(move) < 1) { return; }

    beginSync('source');
    setPreviewScrollTop(current + move);
  }

  /*
    Where the preview was before sync was switched on, so switching it straight back off puts
    the preview back.

    Switching sync on lines the preview up with the source, which can move it a long way - a
    source at the top and a preview read to the bottom meet at the top. Switched off again with
    nothing moved in between, that was a look, not a decision, and the preview goes back. It
    matters most for Preferences, whose Cancel switches sync back off and is meant to leave
    everything as it was, but the toolbar and the View menu behave the same way.

    Kept as a line, which survives a reflow, and with the tab it belongs to. Forgotten the
    moment the reader moves anything - a scroll of either pane, a caret move, a view mode
    change - because from then on the place sync gave the preview is the reader's own, and
    taking it away would be the surprise.
  */
  var placeBeforeSync = null;

  function forgetPlaceBeforeSync() {
    placeBeforeSync = null;
  }

  function setScrollSyncEnabled(enabled) {
    // The host pushes every setting again when the page is rebuilt. A repeat is not the reader
    // switching anything, so it keeps no place, but an "on" still lines the panes up as it
    // always has.
    if (enabled === state.scrollSync) {
      if (enabled) { syncEditorToPreview(); }
      return;
    }

    if (enabled) {
      placeBeforeSync = state.viewMode === 'SideBySide' && els.previewPane.clientHeight > 0
        ? { tabId: state.activeTabId, line: previewTopLine() }
        : null;

      state.scrollSync = true;
      syncEditorToPreview();
      return;
    }

    state.scrollSync = false;

    var place = placeBeforeSync;
    placeBeforeSync = null;

    if (place !== null && place.tabId === state.activeTabId && state.viewMode === 'SideBySide') {
      beginSync('source');
      scrollPreviewToLine(place.line);
    }
  }

  /*
    The preview's half of the same division, measured by the same rule from the preview's side.

    The caret still counts when it is the preview being moved. Its line is found in the
    preview, and the source is scrolled to put the caret at the same height; wherever the caret
    alone decides, that is the exact inverse of what the source does, so wheeling the preview
    and then touching the source does not snap anything back. The reading line is the same third of the way down, read off
    the preview.
  */
  function previewPlacement() {
    // A pane the view mode has hidden measures zero for everything, and there is no position
    // to be read out of it.
    var height = els.previewPane.clientHeight;
    if (height === 0) { return null; }

    var map = lineMap();
    if (map.length === 0) { return null; }

    var scrollTop = els.previewPane.scrollTop;
    var caret = caretLine();
    var caretFraction = (interpolate(map, caret, 'line', 'top') - scrollTop) / height;
    var reading = readingFraction(scrollTop, height);

    return {
      caretLine: caret,
      caretFraction: caretFraction,
      readingLine: interpolate(map, scrollTop + reading * height, 'top', 'line'),
      readingFraction: reading,
      endPull: endPull(scrollTop, previewMaxScrollTop(), height, sourceScrollWeight()),
      weight: state.scrollFollow === 'Scrolling' ? 0 : caretWeight(caretFraction)
    };
  }

  function placeSourceFromPreview(placement) {
    var editor = state.editor;
    var model = editor && editor.getModel();

    if (placement === null || !model) { return; }

    var height = editor.getLayoutInfo().height;
    var atCaret = editorOffsetOf(placement.caretLine) - placement.caretFraction * height;
    var atReading = editorOffsetOf(placement.readingLine) - placement.readingFraction * height;

    // The mirror of placePreviewFromSource: the preview's last screenful walks the source to
    // its own bottom, so the two finish together from this side too.
    var target = pullToBottom(
      atReading + (atCaret - atReading) * placement.weight, editorMaxScrollTop(), placement.endPull,
      editorOffsetOf(placement.caretLine), placement.weight, height);

    // Where the editor was sent, clamped as Monaco will clamp it, so its scroll handler can
    // tell the echo from a wheel. See missedSourceScroll.
    placedEditorScrollTop = clamp(target, 0, editorMaxScrollTop());
    editor.setScrollTop(placedEditorScrollTop);
  }

  function syncPreviewToEditor() {
    if (!state.scrollSync || state.viewMode !== 'SideBySide' || !state.editor) { return; }

    // Between closing the last tab and opening the next there is no model at all.
    if (!state.editor.getModel()) { return; }

    var placement = previewPlacement();
    if (placement === null) { return; }

    beginSync('preview');
    placeSourceFromPreview(placement);
  }

  // ------------------------------------------------------- changing the view

  /*
    A view mode change is the one moment both panes move at once: the pane that stays gets the
    whole window, so it reflows, and the pane that goes measures zero from then on. Neither of
    reanchorPreview's rules covers that by itself - the editor cannot be asked where it was
    once it is hidden, and the preview's pixel count means a different place at the new width.

    So the position is read while the old layout is still standing, kept as a line rather than
    a distance, and applied once the new layout has settled.

    Which pane is read is what the mode answers. On the way into preview view the source is
    what the reader was steering with, so the preview lands where split view's own rule would
    have put it at the full width - the same expression evaluated against the new layout, not
    an approximation of it. On the way out of preview view the reading was done in the preview,
    so the source is the side that gives way and scrolls to meet it, and the preview keeps the
    place it had.
  */
  var pendingModeSwitch = null;

  function captureModeSwitch(from, to) {
    // With sync off the two panes are independent, and a mode change is not the moment to tie
    // them together: each keeps its own place, which is what the block anchor is for.
    if (!state.scrollSync || from === to) { return null; }

    // Following scrolling, the preview beside the source was already where the reader wanted
    // it, nudge and all, so it keeps its own place and the block anchor carries it across.
    if (to === 'Preview' && from === 'SideBySide' && state.scrollFollow === 'Scrolling') {
      return null;
    }

    if (to === 'Preview') {
      var source = sourcePlacement();
      return source === null ? null : { read: 'source', placement: source };
    }

    if (from === 'Preview') {
      var preview = previewPlacement();
      return preview === null ? null : { read: 'preview', placement: preview };
    }

    // Source and split, either way round. The preview was hidden for one of the two, so there
    // is nothing to carry that reanchorPreview's own rules do not already cover.
    return null;
  }

  /*
    Held for two frames rather than spent by the first caller.

    Two separate things ask for the pane to be put back after a switch: setViewMode's own
    frame, and the ResizeObserver that sees the article change width. Observer callbacks run
    after animation frame callbacks, so the second would otherwise overwrite the placement with
    the block anchor a moment later. Both are answered from the same frozen line instead, which
    is why applying it twice, against two layouts, is harmless.

    By the second frame the scroll this produced has been through the preview's scroll handler
    and the block anchor has been taken from it, so the ordinary rules agree with the placement
    and the freeze can go.
  */
  function beginModeSwitch(move) {
    pendingModeSwitch = move;
    if (move === null) { return; }

    // This switch and no other: two of them a frame apart would otherwise have the first one's
    // timer take the second one's placement down with it, a frame before it was due.
    requestAnimationFrame(function () {
      requestAnimationFrame(function () {
        if (pendingModeSwitch === move) { pendingModeSwitch = null; }
      });
    });
  }

  /*
    Anything that deliberately puts a pane somewhere outranks a switch that is still settling,
    and says so here.

    The frozen line is an inference about what the reader was looking at. A heading clicked in
    the outline, a result picked in Find All, a jump to either end of the document, a hand on the
    wheel: none of those is an inference, and they arrive after the switch by design. The host
    moves to a view that can show what it is about to point at, and points at it a message later.
    Without this, the ResizeObserver trailing the switch would take the reader back off it.
  */
  function cancelModeSwitch() {
    pendingModeSwitch = null;
  }

  /*
    Set for the duration of the layout call setViewMode makes, and nowhere else.

    Monaco raises its scroll-changed event from inside layout(), synchronously, whenever the
    call changes what the editor can see - and a view mode change always does. The editor is
    either going display:none, where it measures nothing, or coming back from it, and with word
    wrap on either one re-wraps every line: the scroll height changes, and Monaco puts the pane
    back under the model line it had at the top, which is a scrollTop change into the bargain.

    None of that is the reader moving, but the editor's scroll handler could not tell it from a
    wheel. It canceled the switch and placed the preview under whatever line the editor had been
    left on - on the way out of preview view, wherever the reader was a chapter ago, so the
    preview scrolled back up to meet it. On the way in the same cancel quietly left the carried
    line unused, and the switch looked right only because the block anchor was carrying it. The
    events raised inside that one call are the pane changing shape, and the handler lets them
    pass.

    A flag around the call rather than a check on the event's fields, because the event does
    not say why it fired: a re-wrap and a wheel both change scrollTop.
  */
  var layingOutForModeSwitch = false;

  function applyModeSwitch(move) {
    if (move.read === 'source') {
      beginSync('source');
      placePreviewFromSource(move.placement);
      return;
    }

    beginSync('preview');
    placeSourceFromPreview(move.placement);

    // The preview keeps its place but not its pixel count: it has just reflowed, so the block
    // it was showing is somewhere else now, and its own anchor is what knows where.
    restorePreviewAnchor();
  }

  /*
    Tells the host which source line the preview is showing, for the outline panel to
    highlight.

    Coalesced onto an animation frame rather than debounced. A scroll produces events far
    faster than the panel can usefully repaint, but unlike a search or a re-render there is
    nothing expensive at the far end - so the answer should keep up with the scroll rather
    than arrive a beat after it stops, which is what a debounce would give.

    Whole lines only, and only when the answer moves. previewTopLine is fractional and
    changes on every pixel; the outline cares which heading the line falls under, and that
    cannot change without the integer changing.
  */
  var viewportReportHandle = 0;

  function reportViewportLine() {
    if (!state.outlineTracking) { return; }

    if (viewportReportHandle) { return; }

    viewportReportHandle = requestAnimationFrame(function () {
      viewportReportHandle = 0;

      if (!state.outlineTracking) { return; }

      var line = Math.max(0, Math.floor(previewTopLine()));

      if (line === state.reportedViewportLine) { return; }

      state.reportedViewportLine = line;
      post('viewportLine', { line: line });
    });
  }

  els.previewPane.addEventListener('scroll', function () {
    capturePreviewAnchor();
    reportViewportLine();

    if (syncOwner === 'source') { return; }

    forgetPlaceBeforeSync();
    cancelModeSwitch();
    syncPreviewToEditor();
  }, { passive: true });

  /*
    The map is built once the markdown, diagrams and math are in, but the preview keeps
    changing height after that: an image decodes, a font arrives, a diagram is re-themed.
    Everything below the change moves and the map does not know, so from then on the panes
    disagree by exactly that much, and stay that way until something else rebuilds it.

    Watching the article's size catches every such change at once - and a change of width
    along with them, which is the other half of what this is for. The splitter, the window,
    the outline panel opening, a zoom step: the same document laid out narrower is a taller
    one, so everything below the fold moves whether or not a byte of it changed.

    Either way the preview is put back where it was, by whichever rule reanchorPreview picks;
    the scroll that causes fires as owned by the source and is ignored by the preview's own
    handler, so this cannot feed back on itself.
  */
  if (typeof ResizeObserver === 'function') {
    new ResizeObserver(function () {
      state.lineMapDirty = true;

      // Directly rather than through reanchorPreview, which stands down while the preview owns
      // the sync: a picture arriving moves every tick below it either way.
      scheduleBookmarkRail();
      placeCaretBar();
      placeCodeCopies();

      if (syncOwner !== 'preview') { reanchorPreview(); }
    }).observe(els.preview);
  }

  // ------------------------------------------------------- preview pipeline

  var lazyScripts = {};

  function loadScript(src) {
    if (lazyScripts[src]) { return lazyScripts[src]; }

    lazyScripts[src] = new Promise(function (resolve, reject) {
      var tag = document.createElement('script');
      tag.src = src;
      tag.onload = function () { resolve(); };
      tag.onerror = function () { reject(new Error('Failed to load ' + src)); };
      document.head.appendChild(tag);
    });

    return lazyScripts[src];
  }

  /*
    Monaco installs a global AMD `define` and marks it with `define.amd`. UMD bundles check
    that marker and register themselves as anonymous AMD modules, which Monaco's loader
    rejects: "Can only have one anonymous define call per script file". KaTeX and
    highlight.js both hit this.

    Monaco reads the marker only once, when deciding whether to install itself, and
    registers every module of its own by name. Dropping the marker afterwards therefore
    costs Monaco nothing and lets the other bundles take their ordinary browser path.

    Mermaid needs more than this and is dealt with separately; see mermaid-frame.html.
  */
  function releaseAmdMarker() {
    if (typeof window.define === 'function' && window.define.amd) {
      delete window.define.amd;
    }
  }

  // --- mermaid -------------------------------------------------------------

  var mermaidReady = null;
  var mermaidCache = {};
  var mermaidSeq = 0;

  // Screen drawings still on their way, by definition, and the line they wait in.
  var mermaidInFlight = new Map();
  var mermaidQueue = Promise.resolve();

  /*
    Resolves with the screen drawing of a definition; rejects when it will not parse.

    Two render passes can be walking the page at once - each preview update starts one, and
    the cache only fills when a drawing is finished - so the second used to miss the cache for
    every diagram the first had not finished, and draw it again. A definition already being
    drawn is now waited on rather than drawn twice, the way diagram-output.js does for the
    light drawings. And one render at a time across both passes, because mermaid keeps a
    single working area per document: the passes are each in order, but not with each other.
  */
  function drawForScreen(mermaid, definition) {
    if (mermaidInFlight.has(definition)) { return mermaidInFlight.get(definition); }

    var job = mermaidQueue.then(function () {
      return mermaid.render('mq-diagram-' + (++mermaidSeq), definition);
    }).then(function (result) {
      mermaidCache[definition] = result.svg;
      return result.svg;
    });

    mermaidQueue = job.catch(function () { /* the caller has it */ });
    mermaidInFlight.set(definition, job);

    var settle = function () { mermaidInFlight.delete(definition); };
    job.then(settle, settle);

    return job;
  }

  function mermaidTheme() {
    return state.theme === 'Dark' ? 'dark' : 'default';
  }

  function mermaidOptions() {
    return {
      startOnLoad: false,
      theme: mermaidTheme(),
      // Documents come from the user's own disk, but the preview still refuses
      // arbitrary HTML and click handlers inside diagram labels.
      securityLevel: 'strict',
      suppressErrorRendering: true,
      fontFamily: getComputedStyle(document.documentElement).getPropertyValue('--mq-font-ui').trim(),
      // A note over two participants is as wide as the gap between them, whatever its text,
      // so a long one spills out of its box. Wrapping keeps the text inside. A document can
      // still opt out with %%{init: {"sequence": {"wrap": false}}}%%.
      sequence: { wrap: true }
    };
  }

  // The light drawings take the same options, so a diagram's two drawings differ only in color.
  window.mqDiagramOutput.configure(mermaidOptions);

  /*
    Where a diagram's light drawing lives while the app is dark.

    In dark mode each rendered diagram carries two drawings: mermaid's dark one, which is what
    the screen shows, and the light one beside it in a hidden wrapper. The print stylesheet
    swaps which of the two is shown, so a print or a PDF of this very page is light without
    anything being moved around for it - the same way the text goes light. Everything else
    that leaves the app takes the light drawing out with outputMarkup or outputSvgOf.

    In light mode there is usually one drawing, already the light one, and no wrapper at all.
    The exception is a theme chosen for exports that is not the one on screen: then the drawing
    that leaves the app is a different one in light mode too, and it gets the same wrapper.
    See needsOutputCopy.
  */
  var OUTPUT_COPY = 'mq-diagram-output';

  /// Every light drawing still on its way, so an output can wait for the page to be complete.
  var outputWork = Promise.resolve();

  /// Resolves once every diagram on the page carries its light drawing.
  function whenOutputReady() {
    return outputWork;
  }

  /*
    Gives a rendered block its output drawing, when the one on screen will not do - the app is
    dark, or exports are drawn in a theme of their own.

    From the cache when it is there, which is every keystroke that does not touch the diagram,
    so nothing flickers and nothing waits. Otherwise drawn, and placed only if the block still
    shows the same definition: an edit may have redrawn it in the meantime, and that newer
    block has asked for its own.
  */
  function attachOutputCopy(node, source, key) {
    if (!needsOutputCopy()) { return; }

    // In the export theme's light colors - the drawing that leaves the app is light, and in
    // the theme chosen for exports.
    var definition = themedDefinition(source, 'light', state.exportColorTheme);
    var cached = window.mqDiagramOutput.cached(definition);

    if (cached !== null) {
      placeOutputCopy(node, cached);
      return;
    }

    var job = window.mqDiagramOutput.render(definition).then(function (svg) {
      if (node.isConnected
          && node.getAttribute('data-mq-diagram') === key
          && needsOutputCopy()) {
        placeOutputCopy(node, svg);

        // A pop-out following this diagram is owed its light drawing too.
        if (els.preview.contains(node)) { reportDiagrams(); }
      }
    }).catch(function (err) {
      // The screen drawing parsed, so this should too. If it does not, outputs carry the
      // screen drawing rather than nothing.
      report('warning', 'A diagram could not be drawn for output', err && err.message);
    });

    outputWork = Promise.all([outputWork, job]);
  }

  function placeOutputCopy(node, svg) {
    var screen = node.querySelector(':scope > svg');
    if (!screen) { return; }

    var old = node.querySelector(':scope > .' + OUTPUT_COPY);
    if (old) { old.remove(); }

    var holder = document.createElement('div');
    holder.className = OUTPUT_COPY;
    holder.setAttribute('aria-hidden', 'true');
    holder.innerHTML = tidyDiagram(svg);

    screen.after(holder);
  }

  /// A drawing with its overlapping flowchart labels moved apart, when Preferences asks for
  /// it - see diagram-labels.js. Both drawings of a diagram come through here.
  function tidyDiagram(svg) {
    return state.separateDiagramLabels ? window.mqDiagramLabels.separate(svg) : svg;
  }

  /// The drawing of a rendered block that is fit to leave the app.
  /*
    The equation the Word export means by a block's line and an ordinal: the nth KaTeX render
    whose nearest stamped block is on that line, in document order - the count PreviewHarvest
    keeps when it files each equation's MathML.
  */
  function equationAt(line, ordinal) {
    var seen = 0;
    var all = els.preview.querySelectorAll('.katex');

    for (var i = 0; i < all.length; i++) {
      var block = all[i].closest('[data-src-line]');

      if (block && parseInt(block.getAttribute('data-src-line'), 10) === line) {
        if (seen === ordinal) { return all[i]; }
        seen++;
      }
    }

    return null;
  }

  /*
    KaTeX's stylesheet with its fonts inside it, made once. The picture of an equation is
    drawn in an isolated image document that cannot fetch anything, and KaTeX is all web
    fonts: without them every symbol falls back to a system face and the layout KaTeX measured
    comes apart. So each woff2 the sheet names is read and written into it as a data: URL; the
    woff and ttf fallbacks are dropped, since the browser that draws it reads woff2.
  */
  var katexSheetWithFonts = null;

  function katexOutputSheet() {
    if (katexSheetWithFonts) { return katexSheetWithFonts; }

    katexSheetWithFonts = fetch('vendor/katex/katex.min.css').then(function (response) {
      return response.text();
    }).then(function (css) {
      css = css.replace(/,\s*url\(fonts\/[^)]+\.(?:woff|ttf)\)\s*format\("[^"]+"\)/g, '');

      var names = [];

      css.replace(/url\(fonts\/([^)]+\.woff2)\)/g, function (all, name) {
        if (names.indexOf(name) < 0) { names.push(name); }
        return all;
      });

      return Promise.all(names.map(function (name) {
        return fetch('vendor/katex/fonts/' + name).then(function (response) {
          return response.arrayBuffer();
        }).then(function (buffer) {
          var bytes = new Uint8Array(buffer);
          var text = '';

          for (var i = 0; i < bytes.length; i += 0x8000) {
            text += String.fromCharCode.apply(null, bytes.subarray(i, i + 0x8000));
          }

          css = css.split('url(fonts/' + name + ')').join('url(data:font/woff2;base64,' + btoa(text) + ')');
        });
      })).then(function () { return css; });
    });

    katexSheetWithFonts.catch(function () { katexSheetWithFonts = null; });

    return katexSheetWithFonts;
  }

  /*
    An equation's visible half as a PNG, at twice its size: KaTeX's HTML, with the stylesheet
    and fonts above, inside an SVG foreignObject, rasterized as a diagram is. Light, whatever
    the window shows, because it is leaving the app; a \color the author wrote keeps its color.
  */
  function mathPngOf(equation) {
    var visible = equation.querySelector('.katex-html');

    if (!visible) { return Promise.resolve(''); }

    var rect = visible.getBoundingClientRect();
    var size = getComputedStyle(equation).fontSize;

    // The equation's own width: what is drawn, not the box it is drawn in. A displayed
    // equation's box is the whole column, centered inside it, so measuring the box drew a
    // column-wide picture with the equation at its left end - and Word centered the picture,
    // not the equation. A range over the contents measures the union of the drawn boxes,
    // whatever elements KaTeX set them in.
    var range = document.createRange();

    range.selectNodeContents(visible);

    var drawn = range.getBoundingClientRect();
    var drawnWidth = drawn.width > 0 ? Math.min(drawn.width, rect.width) : rect.width;

    // How far the equation reaches below its baseline, so Word can sit an inline picture on
    // the line rather than on top of it: a zero-size box set beside the equation stands on
    // the baseline. Only for an equation in a line of text; a displayed one has a line of its
    // own. Measured and taken away again before anything paints.
    var depth = 0;

    if (!equation.closest('.katex-display')) {
      var probe = document.createElement('span');

      probe.style.cssText = 'display:inline-block;width:0;height:0;';
      equation.after(probe);
      depth = Math.max(0, rect.bottom - probe.getBoundingClientRect().top);
      probe.remove();
    }

    return katexOutputSheet().then(function (css) {
      var copy = equation.cloneNode(true);
      var width = Math.ceil(drawnWidth) + 4;
      var height = Math.ceil(rect.height) + 4;

      Array.prototype.forEach.call(copy.querySelectorAll('.katex-mathml'), function (mathml) {
        mathml.remove();
      });

      var html = copy.querySelector('.katex-html');

      if (html) { html.style.display = 'inline-block'; }

      copy.style.fontSize = size;

      // A string, not a serialized element tree. markupToPngBase64 parses this as HTML, where a
      // <style> is raw text and no entity in it is decoded - and XMLSerializer writes every ">"
      // in the stylesheet as "&gt;", so each KaTeX rule with a child combinator was thrown away
      // and the picture came out with its parts at the wrong heights and no cancel strokes.
      // The rasterizer serializes the parsed tree itself, correctly, for the image.
      var markup = '<svg xmlns="http://www.w3.org/2000/svg" width="' + width + '" height="' + height
        + '" viewBox="0 0 ' + width + ' ' + height + '">'
        + '<foreignObject width="' + width + '" height="' + height + '">'
        + '<div xmlns="http://www.w3.org/1999/xhtml" style="color:#1b1b1b;padding:2px;white-space:nowrap;">'
        + '<style>' + css + '</style>' + copy.outerHTML
        + '</div></foreignObject></svg>';

      // The depth rides in front of the picture, in CSS pixels, with the padding's 2px below.
      return window.mqDiagramRaster.markupToPngBase64(markup, 2, 0).then(function (png) {
        return png ? (depth + 2).toFixed(2) + '|' + png : '';
      });
    });
  }

  /*
    A copy of a drawing with its look written onto each shape and each run of text as
    presentation attributes: fill, stroke, opacity, the face and size.

    Mermaid styles through a <style> element of class rules, and Word draws an SVG without
    them - spike S6 found it honors only the one rule keyed on the diagram's id - so the pie's
    slices, faded to 70% by a class rule, went into Word at full strength. Presentation
    attributes are the lowest-priority styling an SVG has: a browser still lets the class rules
    win, so the drawing is unchanged anywhere that reads them, and Word, which does not, reads
    these. Taken from the live drawing, because a clone has no computed style; walked in step
    with the clone, which has the same elements in the same order. Never inside a
    foreignObject, whose HTML is not drawn by these.
  */
  var PRESENTED = ['fill', 'fill-opacity', 'stroke', 'stroke-width', 'stroke-opacity', 'stroke-dasharray', 'opacity'];
  var PRESENTED_TEXT = ['font-family', 'font-size', 'font-weight', 'font-style'];
  var SHAPES = { path: 1, rect: 1, circle: 1, ellipse: 1, line: 1, polyline: 1, polygon: 1, text: 2, tspan: 2, textPath: 2 };

  function svgWithPresentation(svg) {
    var copy = svg.cloneNode(true);
    var live = svg.querySelectorAll('*');
    var cloned = copy.querySelectorAll('*');

    if (live.length !== cloned.length) { return copy; }

    for (var i = 0; i < live.length; i++) {
      var kind = SHAPES[live[i].localName];

      if (!kind || live[i].closest('foreignObject')) { continue; }

      var style = getComputedStyle(live[i]);
      var names = kind === 2 ? PRESENTED.concat(PRESENTED_TEXT) : PRESENTED;

      for (var n = 0; n < names.length; n++) {
        var value = style.getPropertyValue(names[n]);

        if (value && !(names[n].indexOf('opacity') >= 0 && value === '1')) {
          cloned[i].setAttribute(names[n], value);
        }
      }
    }

    return copy;
  }

  function outputSvgOf(block) {
    return block.querySelector(':scope > .' + OUTPUT_COPY + ' > svg')
      || block.querySelector(':scope > svg');
  }

  /*
    Some preview markup - always a clone - with each diagram's light drawing in place of its
    screen one. Only the svg element is exchanged, so whatever else hangs on the block, a
    review's comment numbers among it, comes through untouched.
  */
  /*
    Every diagram on the page that would not draw, with the line its source starts on, for the
    PDF's export report. The host cannot know: a diagram
    fails here, in mermaid. The line is Markdig's, counted from zero, as data-src-line carries
    it; the host turns it into the editor's.
  */
  function diagramErrors() {
    return Array.prototype.map.call(els.preview.querySelectorAll('.mq-mermaid-error'), function (error) {
      var block = error.closest('[data-src-line]');

      return {
        line: block ? parseInt(block.getAttribute('data-src-line'), 10) : -1,
        message: error.textContent || ''
      };
    });
  }

  function outputMarkup(root) {
    var copies = root.querySelectorAll('.' + OUTPUT_COPY);

    Array.prototype.forEach.call(copies, function (copy) {
      var light = copy.querySelector('svg');
      var screen = copy.parentNode ? copy.parentNode.querySelector(':scope > svg') : null;

      if (light && screen) { screen.replaceWith(light); }

      copy.remove();
    });

    return root;
  }

  /*
    Mermaid lives in an off-screen same-origin frame with no module loader in it. See the
    comment at the top of mermaid-frame.html for why. The frame is created on first use, so
    a document without diagrams never pays for it.
  */
  /// Diagnostic detail for when the sandbox does not come up, which is otherwise opaque.
  function describeFrame(frame) {
    try {
      var win = frame.contentWindow;
      var doc = frame.contentDocument;

      return '[href=' + (win && win.location ? win.location.href : 'none')
        + ' readyState=' + (doc ? doc.readyState : 'none')
        + ' scripts=' + (doc ? doc.scripts.length : 'none')
        + ' title=' + (doc ? doc.title : 'none') + ']';
    } catch (err) {
      return '[inaccessible: ' + err.message + ']';
    }
  }

  function ensureMermaid() {
    if (mermaidReady) { return mermaidReady; }

    mermaidReady = new Promise(function (resolve, reject) {
      var frame = document.createElement('iframe');
      frame.className = 'mq-diagram-frame';
      frame.setAttribute('aria-hidden', 'true');
      frame.setAttribute('tabindex', '-1');
      frame.setAttribute('title', 'Diagram sandbox');

      var attempts = 0;

      frame.onload = function () {
        // The frame's module script runs after load fires, so wait for it to publish.
        (function waitForModule() {
          var win = frame.contentWindow;

          if (win && win.mermaidReady && win.mermaid) {
            win.mermaid.initialize(mermaidOptions());
            resolve(win.mermaid);
            return;
          }

          // The frame records its own failures, since its errors never reach this window.
          if (win && win.mermaidError) {
            reject(new Error('Diagram sandbox: ' + win.mermaidError));
            return;
          }

          if (++attempts > 200) {
            reject(new Error('The diagram sandbox did not finish loading. ' + describeFrame(frame)));
            return;
          }

          setTimeout(waitForModule, 25);
        }());
      };

      frame.onerror = function () {
        reject(new Error('The diagram sandbox could not be loaded.'));
      };

      frame.src = 'mermaid-frame.html';
      document.body.appendChild(frame);
    });

    return mermaidReady;
  }

  /// Re-initializes an already-loaded mermaid after a theme change.
  function reinitializeMermaid() {
    if (!mermaidReady) { return; }

    mermaidReady = mermaidReady.then(function (mermaid) {
      mermaid.initialize(mermaidOptions());
      return mermaid;
    });
  }

  /*
    Diagrams a pop-out window is currently showing, as "documentId:index" strings, and the
    SVG each was last sent. The host sets the list; nothing is reported for a diagram nobody
    is looking at, which is almost always all of them.
  */
  /*
    Diagrams with a pop-out window open, keyed by the window's own id.

    Each entry follows one diagram through the document by its definition rather than by
    where it sits. Position is not identity: delete the diagram above yours and the window
    would otherwise be handed its neighbour, silently and looking like an ordinary update.

    Content is not identity either, since it changes on every keystroke, so the two work
    together. The definition finds the diagram while it is unchanged. When it cannot be
    found, the number of diagrams in the document says which thing happened: an unchanged
    count means the definition was edited where it stood, and a smaller one means a block
    was deleted - and since ours is the one that cannot be found, it was ours.
  */
  var watchedDiagrams = {};

  /// Diagram count per document as of its last render: the edit-or-delete signal above.
  var diagramCounts = {};

  function setWatchedDiagrams(items) {
    var next = {};

    for (var i = 0; i < items.length; i++) {
      var item = items[i];

      // An entry already following a diagram keeps what it has tracked to. Only a newly
      // opened window starts from the definition the host opened it on.
      next[item.id] = watchedDiagrams[item.id] || {
        id: item.id,
        documentId: item.documentId,
        hash: item.hash,
        index: -1,
        sent: null,
        gone: false,
        invalid: null
      };
    }

    watchedDiagrams = next;
  }

  /*
    Position is a diagram's identity, so every rendered diagram is numbered by where it sits
    in the document. Stamped over all of them rather than only the ones about to render:
    a cached diagram keeps its node but its ordinal can still have moved.
  */
  function numberDiagrams() {
    var all = els.preview.querySelectorAll('pre.mermaid');

    for (var i = 0; i < all.length; i++) {
      all[i].setAttribute('data-mq-index', i);
    }

    return all;
  }

  /// Every diagram in the preview, in document order, with its definition and its markup.
  function currentDiagrams() {
    var blocks = els.preview.querySelectorAll('pre.mermaid');
    var list = [];

    for (var i = 0; i < blocks.length; i++) {
      var block = blocks[i];
      var rendered = block.hasAttribute('data-mq-diagram') ? block.querySelector('svg') : null;

      // A block that failed to parse carries mermaid's own complaint instead of an SVG, and
      // that message is worth passing on rather than reducing to "something is wrong".
      var failure = rendered ? null : block.querySelector('.mq-mermaid-error');

      var output = rendered ? outputSvgOf(block) : null;

      list.push({
        hash: block.getAttribute('data-mq-diagram'),
        svg: rendered ? rendered.outerHTML : null,
        // The drawing a pop-out prints and copies, which is light even when this window is not.
        output: output ? output.outerHTML : null,
        error: failure ? failure.textContent : null
      });
    }

    return list;
  }

  /*
    Position of a diagram with this definition, preferring the one nearest to where the
    window last saw it.

    Two byte-identical diagrams in one document are genuinely indistinguishable, so nearest
    is the best answer available: it keeps a window on the copy it was already following
    rather than jumping to whichever comes first in the document.
  */
  function findDiagram(diagrams, hash, near) {
    var best = -1;

    if (!hash) { return best; }

    for (var i = 0; i < diagrams.length; i++) {
      if (diagrams[i].hash !== hash) { continue; }
      if (best < 0 || Math.abs(i - near) < Math.abs(best - near)) { best = i; }
    }

    return best;
  }

  /// Reports watched diagrams that changed, and any that are no longer in the document.
  function reportDiagrams() {
    if (!state.activeTabId) { return; }

    var diagrams = currentDiagrams();
    var before = diagramCounts[state.activeTabId];

    for (var id in watchedDiagrams) {
      var watched = watchedDiagrams[id];

      // Diagrams in other documents are not on screen to be compared against. They are not
      // gone, merely out of view, and reporting them would be a lie.
      if (watched.documentId !== state.activeTabId) { continue; }

      var at = findDiagram(diagrams, watched.hash, watched.index);

      // Nothing matches the definition, but no block was added or removed: it was edited
      // where it stood, so whatever is still at that position is the same diagram.
      if (at < 0
          && before === diagrams.length
          && watched.index >= 0
          && watched.index < diagrams.length) {
        at = watched.index;
      }

      if (at < 0) {
        // A block went, and the one we cannot account for is this one.
        if (!watched.gone) {
          watched.gone = true;

          // Forgetting what was last sent matters as much as the report itself. Undo brings
          // the diagram back with byte-identical markup, and without this the update that
          // clears the notice would be suppressed as a no-op - leaving the window insisting
          // its source is gone while showing the diagram that is back.
          watched.sent = null;

          post('diagramRemoved', { id: watched.id });
        }

        continue;
      }

      var found = diagrams[at];

      if (!found.svg) {
        // Mermaid said why it could not parse this. The window keeps its last good render -
        // that is the thing you are looking at while fixing the mistake - and says that what
        // it is showing no longer matches the source.
        //
        // Nothing is reported while the block simply has not rendered yet, which is the
        // ordinary state halfway through a keystroke.
        if (found.error && watched.invalid !== found.error) {
          watched.invalid = found.error;

          // As with removal: a corrected diagram often renders byte-identically to the last
          // good one, and the update that clears this notice must not be dropped as a no-op.
          watched.sent = null;

          post('diagramInvalid', { id: watched.id, message: found.error });
        }

        continue;
      }

      watched.gone = false;
      watched.invalid = null;
      watched.index = at;

      // Both drawings count: the light one arrives a moment after the screen one, and the
      // window is owed it even though what it shows has not changed.
      var sent = found.svg + found.output;

      if (watched.sent === sent) { continue; }

      watched.hash = found.hash;
      watched.sent = sent;

      post('diagramUpdated', {
        id: watched.id,
        hash: found.hash,
        index: at,
        svg: found.svg,
        outputSvg: found.output
      });
    }

    diagramCounts[state.activeTabId] = diagrams.length;
  }

  /// A closed document takes its diagrams with it, and reopening it makes new ones.
  function reportDiagramsGone(documentId) {
    for (var id in watchedDiagrams) {
      var watched = watchedDiagrams[id];

      if (watched.documentId !== documentId || watched.gone) { continue; }

      watched.gone = true;
      watched.sent = null;

      post('diagramRemoved', { id: watched.id });
    }

    delete diagramCounts[documentId];
  }

  /*
    Draws every diagram under `root`, which is the preview unless an export says otherwise.

    `silent` is what an export passes. The numbering and the report tell the host which
    diagrams the *reader* is looking at, so that double-clicking one raises the right pop-out
    window - and a document being rendered off-screen for a Folio is not what anyone is
    looking at. Reporting from there would renumber the diagrams under the reader's pointer
    and hand the pop-out windows a document nobody opened.

    It also means the markup is leaving the app, so its diagrams are drawn light and only
    light - see diagram-output.js. The off-screen pass draws them with the output mermaid,
    which has a frame of its own, so it no longer shares the preview's working area.
  */
  function renderDiagrams(root, silent) {
    var nodes = (root || els.preview).querySelectorAll('pre.mermaid:not([data-processed])');

    if (nodes.length === 0) {
      if (!silent) {
        // Still renumber: an edit elsewhere in the document can move a cached diagram.
        numberDiagrams();
        reportDiagrams();
      }

      return Promise.resolve();
    }

    // Rendered one at a time: mermaid keeps a single working area per document, so
    // concurrent renders in the same frame interfere with each other.
    return ensureMermaid().then(function (mermaid) {
      var chain = Promise.resolve();

      for (var i = 0; i < nodes.length; i++) {
        chain = chain.then(renderOneDiagramLater(mermaid, nodes[i], !!silent));
      }

      return chain;
    }).then(function () {
      if (silent) { return; }

      numberDiagrams();
      reportDiagrams();
    }).catch(function (err) {
      report('warning', 'Mermaid failed to load', err && err.message);
    });
  }

  function renderOneDiagramLater(mermaid, node, output) {
    return function () { return renderOneDiagram(mermaid, node, output); };
  }

  /*
    Identifies a diagram by its definition, for the pop-out windows.

    Rendering replaces the node's text with SVG, so the definition is gone by the time
    anyone double-clicks; this is stamped on the node while it is still available. Hashing
    rather than storing the source keeps the attribute short, and makes the same diagram in
    two tabs resolve to the same window, which is the behavior one expects.

    djb2. A hash collision would only ever raise the wrong pop-out.
  */
  function diagramKey(source) {
    var hash = 5381;

    for (var i = 0; i < source.length; i++) {
      hash = (((hash << 5) + hash) + source.charCodeAt(i)) | 0;
    }

    return (hash >>> 0).toString(36);
  }

  /*
    Dark mode, and a band the author painted light.

    A sequence diagram's `rect rgb(...)` region is a highlight behind the messages, and
    authors pick pale colors for it - they are writing for a white page. Under mermaid's dark
    theme the messages, arrows and dashed lines over it are drawn in light gray, so a pale band
    made them all but disappear. The author's color is kept as a hue and flipped in lightness:
    a pale blue band becomes a deep blue one, and the light ink reads on it again. A band that
    is already dark is left exactly as written.

    The screen drawing only, and only while the app is dark. Prints and exports take the light
    drawing, where the pale color was right all along, and a diagram that names its own theme
    keeps it - that is a light drawing too, and its ink is dark.
  */
  // The dark shade of an author's light color, and the colorbox pass - shared with the
  // cheatsheet, so they live in color-theme.js.
  var darkShadeOf = window.mqColorTheme.darkShadeOf;

  function shadeMathBackgrounds(root) {
    window.mqColorTheme.shadeMathBackgrounds(root || els.preview);
  }

  // Shared with the cheatsheet, so they live in color-theme.js, which explains them.
  var namesOwnTheme = window.mqColorTheme.namesOwnTheme;

  /*
    The definition mermaid draws, in the color theme's diagram colors - see color-theme.js.

    `mode` is the palette: 'dark' for the screen in dark mode, 'light' for the screen in light
    mode and for every drawing that leaves the app, which is on white. `themeId` is the theme, the
    screen's when it is left out; a drawing that leaves the app passes the export theme.
  */
  function themedDefinition(source, mode, themeId) {
    var theme = state.colorThemes[themeId || state.colorTheme];
    var palette = theme ? (mode === 'dark' ? theme.dark : theme.light) : null;

    return window.mqColorTheme.themedDefinition(source, palette, mode);
  }

  function darkenLightBands(node, source) {
    if (mermaidTheme() !== 'dark' || namesOwnTheme(source)) { return; }

    var bands = node.querySelectorAll(':scope > svg rect.rect');

    for (var i = 0; i < bands.length; i++) {
      var shade = darkShadeOf(getComputedStyle(bands[i]).fill);

      if (shade) { bands[i].style.fill = shade; }
    }
  }


  /*
    `output` is what the off-screen export pass passes: the markup is leaving the app, so it
    gets the light drawing alone, from the output mermaid, and never the screen's.
  */
  /*
    What each drawn diagram was drawn from. Drawing replaces the block's text with the SVG, so
    the definition is gone from the page once it is drawn; it is kept here, against the block,
    for redrawDiagrams to draw it again in place. Weak, so a block the page has thrown away
    takes its definition with it.
  */
  var diagramSources = new WeakMap();

  /// `source` is passed when the block's own text is already a drawing - a redraw in place.
  function renderOneDiagram(mermaid, node, output, source) {
    // A block a newer render has already thrown out of the page. Its pass is still walking
    // the blocks it found, but nobody will see this one: drawing it would only hold up the
    // newer pass's mermaid work behind it.
    if (!output && !node.isConnected) { return Promise.resolve(); }

    if (source === undefined) { source = node.textContent; }
    var key = diagramKey(source);

    // The definition mermaid is actually given: the author's, with the color theme's diagram
    // colors in front of it. It is also the cache key - it carries the colors, so a drawing
    // made under one theme is never handed out under another - while the pop-out windows
    // keep identifying a diagram by what the author wrote (key, above).
    var definition = themedDefinition(source, mermaidTheme() === 'dark' ? 'dark' : 'light');
    var cached = mermaidCache[definition];

    function place(svg) {
      node.innerHTML = tidyDiagram(svg);
      diagramSources.set(node, source);
      node.setAttribute('data-processed', 'true');
      node.setAttribute('data-mq-diagram', key);
      state.lineMapDirty = true;
    }

    var rendering;

    if (output) {
      rendering = window.mqDiagramOutput.render(themedDefinition(source, 'light', state.exportColorTheme)).then(place);
    } else if (cached) {
      // Re-rendering an unchanged diagram on every keystroke is the single biggest
      // cost in a document full of diagrams, so cache the SVG by its definition.
      place(cached);
      darkenLightBands(node, source);
      attachOutputCopy(node, source, key);
      return Promise.resolve();
    } else {
      rendering = drawForScreen(mermaid, definition).then(function (svg) {
        place(svg);
        darkenLightBands(node, source);
        attachOutputCopy(node, source, key);
      });
    }

    return rendering.catch(function (err) {
      var message = document.createElement('span');
      message.className = 'mq-mermaid-error';
      message.textContent = 'Diagram error: ' + ((err && err.message) || 'could not be parsed');
      node.textContent = '';
      node.appendChild(message);
      node.setAttribute('data-processed', 'true');
      state.lineMapDirty = true;
    });
  }

  // --- math ---------------------------------------------------------------

  var katexReady = null;

  // With the AMD marker gone, both files take their browser path and publish globals.
  function ensureKatex() {
    if (katexReady) { return katexReady; }

    katexReady = loadScript('vendor/katex/katex.min.js')
      .then(function () { return loadScript('vendor/katex/auto-render.min.js'); })
      .then(function () { return window.renderMathInElement; });

    return katexReady;
  }

  function renderMath(root) {
    root = root || els.preview;

    if (root.querySelector('.math') === null) { return Promise.resolve(); }

    return ensureKatex().then(function (renderMathInElement) {
      renderMathInElement(root, {
        delimiters: [
          { left: '\\[', right: '\\]', display: true },
          { left: '\\(', right: '\\)', display: false }
        ],
        // Never into math already drawn. Each equation keeps its TeX in a hidden MathML
        // annotation, and a second pass over the preview found the "\(...\)" inside
        // \colorbox{yellow}{\(\text{...}\)} there and drew a whole equation inside the
        // annotation. The Word export then cut the equation at the inner </math>, could not
        // read it, and wrote line 1119 of the fixture as its source - only on the exports that
        // came after such a pass, which is why it came and went.
        ignoredClasses: ['katex'],
        throwOnError: false,
        errorColor: 'var(--mq-danger)'
      });
      shadeMathBackgrounds(root);
      numberEquations(root);
      state.lineMapDirty = true;
    }).catch(function (err) {
      report('warning', 'KaTeX failed to load', err && err.message);
    });
  }

  /*
    The numbers of numbered equations - each line of an align, each equation - written as text
    rather than left to KaTeX's CSS counter.

    KaTeX numbers through a counter it resets on body and steps on each .eqn-num::before. The
    preview printed "(1)" on every line, because each display is set inside boxes that scope
    the counter afresh, and the paged PDF printed "(0)", because Paged.js rewrites counter rules
    as it splits the document into pages. Counted here in document order, across the whole
    document as AMS numbers them, and put on the element itself, so every copy of the markup -
    the print, the PDF, an HTML export - carries the number with it. app.css shows the
    attribute in place of the counter.

    `root` is always a whole document - the preview, or the copy an export renders - so the
    count is the document's, never a fragment's.
  */
  function numberEquations(root) {
    var numbers = root.querySelectorAll('.katex .eqn-num');

    for (var i = 0; i < numbers.length; i++) {
      numbers[i].setAttribute('data-mq-eqn', '(' + (i + 1) + ')');
    }
  }

  // --- code highlighting ---------------------------------------------------

  /*
    Preview code blocks are highlighted by highlight.js rather than by Monaco's colorizer.

    Monaco can colorize, but it fetches each language grammar on demand through the AMD
    loader, and those fetches would collide with the window in which mermaid needs `define`
    to be absent. highlight.js is a single self-contained bundle with no loader involvement,
    which removes the interleaving entirely: after start-up Monaco loads nothing further, so
    hiding `define` for mermaid is safe by construction.
  */

  /*
    The token colors are not chosen here. syntax.css maps highlight.js's classes onto the
    color theme's syntax slots, which follow data-theme like every other color, so a mode
    switch and a print need nothing from this side.
  */
  var highlightReady = null;

  function ensureHighlighter() {
    if (highlightReady) { return highlightReady; }

    highlightReady = loadScript('vendor/highlight/highlight.min.js')
      .then(function () { return window.hljs; });

    return highlightReady;
  }

  function highlightCode(root) {
    var blocks = (root || els.preview).querySelectorAll('pre > code[class*="language-"]');
    if (blocks.length === 0) { return Promise.resolve(); }

    return ensureHighlighter().then(function (hljs) {
      if (!hljs) { return; }

      for (var i = 0; i < blocks.length; i++) {
        highlightOne(hljs, blocks[i]);
      }
    }).catch(function (err) {
      report('warning', 'Syntax highlighting is unavailable', err && err.message);
    });
  }

  function highlightOne(hljs, block) {
    var match = /language-([\w#+.-]+)/.exec(block.className);
    if (!match) { return; }

    var language = match[1].toLowerCase();

    // An unregistered language would throw; plain text is the right fallback.
    if (!hljs.getLanguage(language)) { return; }

    try {
      var result = hljs.highlight(block.textContent, { language: language, ignoreIllegals: true });
      block.innerHTML = result.value;
      block.classList.add('hljs');
    } catch (err) {
      /* Leave the block as plain text. */
    }
  }

  // --- link and asset rewriting -------------------------------------------

  function isAbsolute(url) {
    return /^[a-z][a-z0-9+.-]*:/i.test(url) || url.indexOf('//') === 0;
  }

  // Relative paths in a document resolve against the file's own folder, which the
  // host maps to the marqora.document virtual origin.
  /*
    Points every relative media reference at the virtual host that serves the document's folder.

    "poster" is here as well as "src": a video's poster frame is a relative reference like any
    other and used to be left behind, so it silently never loaded.

    The ".." guard is the subtle half. Concatenating the base and the path let the URL parser
    resolve the result, so "../secrets.png" became "https://marqora.document/secrets.png" - a
    path that looks like it is inside the folder and is then served from inside it. That is not
    a broken image, which is what it was mistaken for; it is the wrong image, or a 404 for a file
    the author never named. The host refuses to leave the folder anyway, so nothing could escape,
    but the reference has to be left alone rather than quietly rewritten into a different one.
  */
  function rewriteRelativeUrls() {
    if (!state.documentBaseUrl) { return; }

    var media = els.preview.querySelectorAll(
      'img[src], video[src], source[src], audio[src], video[poster]');

    for (var i = 0; i < media.length; i++) {
      rewriteAttribute(media[i], 'src');
      rewriteAttribute(media[i], 'poster');
    }

    function rewriteAttribute(element, name) {
      var value = element.getAttribute(name);

      if (!value || isAbsolute(value) || value.charAt(0) === '#') { return; }

      var path = value.replace(/^\.\//, '');

      // Left exactly as written, so it fails as the dead reference it is rather than resolving
      // to a neighbour. The link check reports it in the source, which is where the fix goes.
      if (/(^|\/)\.\.(\/|$)/.test(path)) { return; }

      element.setAttribute(name, state.documentBaseUrl + path);
    }
  }

  /*
    Says, in the preview, that something is here which this app will not fetch.

    Without it the preview lies by omission. A blocked picture collapses to nothing - an empty
    alt gives a zero-sized box - so a reader checking their finished document sees two paragraphs
    sitting next to each other with no hint that a screenshot belongs between them and will be
    there on GitHub. The source pane has said so all along, but the preview is where people read
    their own work.

    The placeholder is drawn entirely by CSS, from a data attribute, and that is load-bearing
    rather than tidy. Two things take their markup from this DOM - Copy as Rich Text, and the
    printer - and neither may carry Marqora's own commentary into somebody's document. Generated
    content does not serialize into innerHTML, so a paste into Outlook gets the original
    <img src="https://..."> and loads it exactly as it should; print hides it in the stylesheet.
    Replacing the element instead would have put a violet chip in both.
  */
  function markBlockedMedia() {
    // An unsaved document has no folder, so every relative reference is unresolvable and every
    // picture would wear one of these. The source pane stays quiet for the same reason - see
    // LinkChecks, which gives up without a folder - and the two surfaces agree or neither is
    // believed.
    if (!state.documentBaseUrl) { return; }

    var media = els.preview.querySelectorAll(
      'img[src], video[src], audio[src], iframe[src], embed[src]');

    for (var i = 0; i < media.length; i++) {
      var element = media[i];
      var source = element.getAttribute('src');

      if (!willNotLoad(source)) { continue; }

      // Already wrapped: updatePreview replaces the whole subtree each time, so this only
      // guards against a second pass over the same nodes.
      var parent = element.parentNode;
      if (parent && parent.classList && parent.classList.contains('mq-blocked-media')) { continue; }

      // A web address is a place the reader can be sent without Marqora ever fetching it -
      // the same distinction LinkChecks draws between RemoteMedia and OutsideFolder. Only that
      // case gets a real <a>; a file elsewhere on this machine stays a plain span; navigating a
      // reader's browser there would name a path on someone else's disk about their own.
      var remote = isRemoteAddress(source);
      var wrapper = document.createElement(remote ? 'a' : 'span');
      wrapper.className = 'mq-blocked-media';
      wrapper.setAttribute('data-mq-blocked', blockedLabel(element, source));

      // The source pane's hover is the authority on why; this is the short version, because a
      // chip in the middle of a paragraph cannot carry two sentences.
      wrapper.title = remote
        ? 'Not shown here. Marqora does not load content from the web, and serves pictures '
          + 'only from the document\'s own folder. Click to open it in your browser.'
        : 'Not shown here. Marqora does not load content from the web, '
          + "and serves pictures only from the document's own folder.";

      if (remote) {
        // The existing delegated click handler on els.preview (see "a[href]" below) already
        // hands any absolute href to the host as linkActivated, so nothing more is wired here.
        wrapper.setAttribute('href', source);
      }

      parent.insertBefore(wrapper, element);
      wrapper.appendChild(element);
    }
  }

  /*
    Whether an address is one written for the web, as opposed to a local path this app refuses
    for a different reason (outside the document's folder). Mirrors MediaTarget.Classify's
    Remote case: http:, https:, or the protocol-relative "//host/path" form.
  */
  function isRemoteAddress(source) {
    return /^https?:/i.test(source) || source.indexOf('//') === 0;
  }

  /*
    Whether an address is one the preview can actually fetch.

    Everything servable has already been pointed at the document's virtual origin by
    rewriteRelativeUrls, so the test is simply whether it ended up there. That catches the web
    addresses, the drive letters, the file: URLs and the "../" references left as written, all
    with one rule and no list of schemes to keep in step with the analyzer's.
  */
  function willNotLoad(url) {
    if (!url) { return false; }
    if (url.indexOf('data:') === 0 || url.indexOf('blob:') === 0) { return false; }

    return url.indexOf(state.documentBaseUrl) !== 0;
  }

  /*
    What the chip says: the author's own description if they wrote one, and the host otherwise.

    Alt text first because it is the better answer - it is what the picture was of, in the words
    of whoever put it there. The host is the fallback rather than an addition, since a row of
    eight build badges has no alt text between them and "img.shields.io" eight times is at least
    eight true statements.
  */
  function blockedLabel(element, source) {
    var alt = (element.getAttribute('alt') || '').trim();

    if (alt) { return 'not shown - ' + alt; }

    var label = source;

    if (isRemoteAddress(source)) {
      try {
        label = new URL(source.indexOf('//') === 0 ? 'https:' + source : source).host || source;
      } catch (err) {
        /* Not a parseable address; the raw text says more than nothing. */
      }
    } else {
      // A path rather than an address. The file name says more in the room available than the
      // folders above it do, and "C:\Users\...\Pictures\screenshots\2026\q1\shot.png" in the
      // middle of a paragraph is a chip wider than the paragraph.
      var segments = source.replace(/\\/g, '/').split('/');
      label = segments[segments.length - 1] || source;
    }

    return 'not shown - ' + label;
  }

  /*
    A copy of the preview with this app's own commentary taken back out, for markup that leaves.

    The chip is generated content, so it was never going to serialize on its own - but the
    wrapper around it does, and the wrapper is what hides the picture. Exported as-is, an HTML
    file carries a hidden <img> and a stylesheet saying "not shown", which is a lie the moment
    somebody opens it: their browser has a network and would have loaded it perfectly well.
    Unwrapping restores the element to exactly what Markdig produced.

    Applied at both points that serialize this pane - Export HTML and Copy as Rich Text - rather
    than inside each exporter on the host side, so the rule lives next to the code that adds the
    wrapper in the first place.

    Two paths deliberately do not come through here. A Folio is built by requestExportHtml from
    the host's own Markdig markup rather than from this DOM, so it never sees a wrapper to
    remove. And the printer serializes nothing at all - it paints this very DOM, and there the
    chip is wanted, because a picture that cannot be fetched cannot be in the PDF either and a
    small honest chip beats the gray rectangle an unhidden iframe leaves behind. See app.css.
  */
  function withoutBlockedChips(root) {
    var clone = root.cloneNode(true);
    var wrapped = clone.querySelectorAll('.mq-blocked-media');

    for (var i = 0; i < wrapped.length; i++) {
      var wrapper = wrapped[i];

      while (wrapper.firstChild) {
        wrapper.parentNode.insertBefore(wrapper.firstChild, wrapper);
      }

      wrapper.parentNode.removeChild(wrapper);
    }

    return clone;
  }

  function wrapWideTables(root) {
    var tables = (root || els.preview).querySelectorAll('table');

    for (var i = 0; i < tables.length; i++) {
      var table = tables[i];
      if (table.parentElement && table.parentElement.classList.contains('mq-table-scroll')) { continue; }

      var wrapper = document.createElement('div');
      wrapper.className = 'mq-table-scroll';
      table.parentElement.insertBefore(wrapper, table);
      wrapper.appendChild(table);
    }
  }

  /*
    Double-clicking a diagram opens it in its own window.

    The rendered SVG goes across rather than the definition, so the new window needs neither
    mermaid nor a render pass and cannot disagree with what is on screen. The key travels
    with it so the host can raise an existing window instead of opening a second one.

    Whether Shift was held goes too, raw. It is not "open maximized" yet: the host inverts
    the "Maximize opened diagrams" preference with it, and the preference lives on that side
    along with every other one rather than being pushed in here to be read back out.
  */
  els.preview.addEventListener('dblclick', function (e) {
    var diagram = e.target.closest ? e.target.closest('pre.mermaid[data-mq-diagram]') : null;
    if (!diagram) { return; }

    // A comment's number in the diagram's corner opens the comment, not the diagram.
    if (e.target.closest('mark.mq-comment')) { return; }

    var svg = diagram.querySelector('svg');
    if (!svg) { return; }

    // Otherwise the double-click also selects the text under the pointer, leaving the
    // preview with a highlighted run once the new window takes focus.
    e.preventDefault();
    var selection = window.getSelection();
    if (selection) { selection.removeAllRanges(); }

    post('diagramActivated', {
      documentId: state.activeTabId,
      index: Number(diagram.getAttribute('data-mq-index')),
      hash: diagram.getAttribute('data-mq-diagram'),
      svg: svg.outerHTML,
      outputSvg: outputSvgOf(diagram).outerHTML,
      shift: e.shiftKey
    });
  });

  // ------------------------------------------------------------ picture windows

  /*
    Double-clicking a picture opens it in its own window, as a diagram does.

    Only the address goes across, never a path: the host resolves it against the posting tab's
    folder, so the page cannot name a file outside it. A web picture never gets here - the
    preview does not load one, and it sits in a "not shown here" chip - and a linked picture
    follows its link instead, because the first click of a double-click already has.
  */
  function openablePicture(target) {
    var img = target && target.closest ? target.closest('img') : null;
    if (!img || !els.preview.contains(img)) { return null; }

    if (img.closest('a[href]') || img.closest('.mq-blocked-media') || img.closest('pre.mermaid')) { return null; }

    // A picture that did not load has nothing to show; one that is still loading will be
    // offered once it has.
    if (!img.complete || img.naturalWidth === 0) { return null; }

    return img;
  }

  els.preview.addEventListener('dblclick', function (e) {
    // A comment wins, as it does over a diagram: its own handler opens it for editing.
    if (e.target.closest && e.target.closest('mark.mq-comment')) { return; }

    var img = openablePicture(e.target);
    if (!img) { return; }

    e.preventDefault();
    var selection = window.getSelection();
    if (selection) { selection.removeAllRanges(); }

    hideImageHint();

    post('imageActivated', {
      documentId: state.activeTabId,
      src: img.currentSrc || img.src,
      shift: e.shiftKey
    });
  });

  /*
    The "Double-click to open" label over a hovered picture, the same pill a diagram shows.

    A diagram draws its label with ::after, which an <img> never renders, and wrapping every
    picture to carry one would put Marqora's markup into Copy as Rich Text, print and every
    export, which all read the preview's DOM. So there is one label for the whole preview,
    outside the document, placed over whichever picture the pointer is on. The outline and the
    pointer are plain :hover rules on the picture itself (app.css), which add nothing to the
    markup.

    A picture smaller than the label - an icon in a line of text - gets the outline and the
    pointer only: the label would cover more than the picture.
  */
  var imageHint = document.createElement('div');
  imageHint.className = 'mq-image-hint';
  imageHint.textContent = 'Double-click to open';
  imageHint.setAttribute('aria-hidden', 'true');
  imageHint.hidden = true;
  document.body.appendChild(imageHint);

  var IMAGE_HINT_MIN_WIDTH = 120;
  var IMAGE_HINT_MIN_HEIGHT = 48;

  /*
    Pictures whose file was saved again while the app was open.

    This page is one document for the whole session, and Chromium keeps every picture it has
    loaded for as long as the document lives: an img asking for an address it has asked for
    before is handed the same picture, cache headers or not. So a picture saved in Paint
    stayed old here however often the preview was drawn.

    The host watches the files the preview has shown, and sends a changed one's new bytes
    (pictureChanged), then the list of the active document's changed pictures by their path
    from its folder (changedPictures). The new picture is drawn with a style rule - content:
    url(blob:...) on the img, matched by its src - in a style element outside the article.
    Nothing about the img itself changes, and that is load-bearing: Copy as Rich Text, the
    exports, the print and Copy Image Address all take the src, and each of those reads the
    file afresh, so they were never stale. A blob address in the markup would have gone out
    with them and pointed at nothing.
  */
  var changedPictures = { blobs: {}, entries: [], style: null };

  function applyChangedPictures() {
    if (!changedPictures.style) {
      changedPictures.style = document.createElement('style');
      changedPictures.style.id = 'mq-changed-pictures';
      document.head.appendChild(changedPictures.style);
    }

    var byPath = {};
    var any = false;

    changedPictures.entries.forEach(function (entry) {
      var blob = changedPictures.blobs[entry.key];
      if (blob) {
        byPath[String(entry.rel).toLowerCase()] = blob;
        any = true;
      }
    });

    var rules = [];

    if (any && state.documentBaseUrl) {
      var seen = {};
      var pictures = els.preview.querySelectorAll('img[src]');

      for (var i = 0; i < pictures.length; i++) {
        var src = pictures[i].getAttribute('src');

        if (seen[src] || src.indexOf(state.documentBaseUrl) !== 0) { continue; }
        seen[src] = true;

        var path;
        try {
          path = decodeURIComponent(new URL(src).pathname.slice(1)).toLowerCase();
        } catch (err) {
          continue;
        }

        if (byPath[path]) {
          rules.push('#preview img[src="' + src.replace(/["\\]/g, '\\$&') + '"] { content: url("'
            + byPath[path] + '"); }');
        }
      }
    }

    changedPictures.style.textContent = rules.join('\n');
  }

  function hideImageHint() {
    // Hoisted, so a render that runs before this part of the file has would find no label.
    if (!imageHint) { return; }

    imageHint.hidden = true;
    imageHint.classList.remove('mq-image-hint--on');
  }

  function showImageHint(img) {
    var box = img.getBoundingClientRect();

    if (box.width < IMAGE_HINT_MIN_WIDTH || box.height < IMAGE_HINT_MIN_HEIGHT) {
      hideImageHint();
      return;
    }

    var pane = els.previewPane.getBoundingClientRect();

    imageHint.hidden = false;

    // Top right of the visible part of the picture, as a diagram's sits at its top right.
    var top = Math.max(box.top, pane.top) + 8;
    var right = Math.min(box.right, pane.right);

    imageHint.style.top = top + 'px';
    imageHint.style.left = (right - imageHint.offsetWidth - 10) + 'px';

    // A frame later, so the fade runs rather than the pill simply appearing.
    window.requestAnimationFrame(function () { imageHint.classList.add('mq-image-hint--on'); });
  }

  els.preview.addEventListener('mouseover', function (e) {
    var img = openablePicture(e.target);

    if (img) {
      showImageHint(img);
    } else {
      hideImageHint();
    }
  });

  els.preview.addEventListener('mouseleave', hideImageHint);
  els.previewPane.addEventListener('scroll', hideImageHint, { passive: true });

  /*
    The Copy icon at the top right of every code block: two pages, one over the other, always
    there but faint, and solid under the pointer. A check mark stands in for a moment after a
    click.

    The icons stand in a layer of their own inside the pane, beside the article, as the caret
    bar does - never in the blocks themselves. Copy as Rich Text, the HTML export and the printer
    all read the article, and an icon in every block would have gone out with them. Inside the
    pane rather than fixed to the window, they scroll with the page. Measured rather than laid
    out, so placeCodeCopies runs after every render and from the article's ResizeObserver, which
    sees pictures arriving, diagrams drawn, a zoom step and the pane changing width.

    A diagram is a pre too but is left out: its corner already carries "Double-click to open",
    and its own right-click menu copies it.

    What is copied is the code element's text, which is the fenced block's content as written:
    syntax coloring and review marks are elements around the text, never text of their own.
    Markdig ends every block with a newline the author did not see as a line, so it is dropped.
    The page hands the text to the host, which owns the clipboard (ClipboardText). Reading only,
    so it is allowed from the preview.
  */
  var CODE_COPY_ICON =
    '<svg viewBox="0 0 16 16" width="14" height="14" aria-hidden="true" fill="none" '
    + 'stroke="currentColor" stroke-width="1.3" stroke-linejoin="round">'
    + '<rect x="5.5" y="5.5" width="8" height="9" rx="1.5"/>'
    + '<path d="M10.5 3.5v-.5a1.5 1.5 0 0 0-1.5-1.5H4A1.5 1.5 0 0 0 2.5 3v7A1.5 1.5 0 0 0 4 11.5h.5"/>'
    + '</svg>';
  var CODE_COPIED_ICON =
    '<svg viewBox="0 0 16 16" width="14" height="14" aria-hidden="true" fill="none" '
    + 'stroke="currentColor" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round">'
    + '<path d="M3 8.5l3.2 3L13 4.5"/>'
    + '</svg>';

  // The icon's square (app.css) and its inset from the block's corner.
  var CODE_COPY_SIZE = 24;
  var CODE_COPY_INSET = 4;

  var codeCopyLayer = document.createElement('div');
  codeCopyLayer.className = 'mq-code-copy-layer';
  els.previewPane.appendChild(codeCopyLayer);

  /// The blocks the icons stand for, in the order of the layer's buttons.
  var codeCopyBlocks = [];

  function copyableCodeBlocks() {
    return Array.prototype.filter.call(els.preview.querySelectorAll('pre:not(.mermaid)'), function (pre) {
      return !!pre.querySelector(':scope > code');
    });
  }

  function showCodeCopyIcon(button, copied) {
    button.innerHTML = copied ? CODE_COPIED_ICON : CODE_COPY_ICON;
    button.title = copied ? 'Copied' : 'Copy';
  }

  function makeCodeCopyButton() {
    var button = document.createElement('button');
    button.type = 'button';
    button.className = 'mq-code-copy';
    button.setAttribute('aria-label', 'Copy this code block');
    showCodeCopyIcon(button, false);
    return button;
  }

  function placeCodeCopies() {
    // Hoisted, so a render that runs before this part of the file has would find no layer.
    if (!codeCopyLayer) { return; }

    var blocks = copyableCodeBlocks();
    var buttons = codeCopyLayer.children;

    while (buttons.length < blocks.length) { codeCopyLayer.appendChild(makeCodeCopyButton()); }
    while (buttons.length > blocks.length) { codeCopyLayer.removeChild(codeCopyLayer.lastChild); }

    codeCopyBlocks = blocks;
    if (blocks.length === 0) { return; }

    var pane = els.previewPane;
    var paneBox = pane.getBoundingClientRect();

    for (var i = 0; i < blocks.length; i++) {
      var box = blocks[i].getBoundingClientRect();
      var button = buttons[i];

      // Source view leaves the preview no width, and nothing in it laid out to sit over.
      button.hidden = box.width < CODE_COPY_SIZE + 2 * CODE_COPY_INSET;
      button.style.top = (box.top - paneBox.top + pane.scrollTop + CODE_COPY_INSET) + 'px';
      button.style.left = (box.right - paneBox.left + pane.scrollLeft - CODE_COPY_SIZE - CODE_COPY_INSET) + 'px';
    }
  }

  // Pressing the icon must not take away a selection the reader has made.
  codeCopyLayer.addEventListener('mousedown', function (e) {
    if (e.target.closest('.mq-code-copy')) { e.preventDefault(); }
  });

  codeCopyLayer.addEventListener('click', function (e) {
    var button = e.target.closest('.mq-code-copy');
    if (!button) { return; }

    e.preventDefault();

    var pre = codeCopyBlocks[Array.prototype.indexOf.call(codeCopyLayer.children, button)];
    var code = pre && pre.isConnected ? pre.querySelector(':scope > code') : null;
    var text = (code ? code.textContent : '').replace(/\r?\n$/, '');
    if (!text) { return; }

    post('copyCodeBlock', { text: text });

    showCodeCopyIcon(button, true);
    window.clearTimeout(button.mqCopiedTimer);
    button.mqCopiedTimer = window.setTimeout(function () { showCodeCopyIcon(button, false); }, 1500);
  });

  els.preview.addEventListener('click', function (e) {
    // A comment wins over a link it sits on while a review is on: the reviewer is reading, and
    // following the link would take them away from the comment they just clicked. A click that
    // ends a drag is a selection, not a click on the comment under the pointer.
    var comment = e.target.closest ? e.target.closest('mark.mq-comment') : null;
    var dragged = window.getSelection && !window.getSelection().isCollapsed;

    if (comment && activeReview() && !dragged) {
      e.preventDefault();
      post('commentActivated', { documentId: state.activeTabId, id: comment.getAttribute('data-comment') });
      return;
    }

    var anchor = e.target.closest ? e.target.closest('a[href]') : null;
    if (!anchor) { return; }

    e.preventDefault();
    var href = anchor.getAttribute('href');

    if (href.charAt(0) === '#') {
      var target = els.preview.querySelector('[id="' + CSS.escape(href.slice(1)) + '"]');
      if (target) { target.scrollIntoView({ behavior: 'smooth', block: 'start' }); }
      return;
    }

    // Everything else is the host's decision, so it can open the default browser
    // or load a sibling markdown file in place.
    post('linkActivated', { url: isAbsolute(href) ? href : (state.documentBaseUrl + href) });
  });

  /*
    Where a link goes, said while the pointer is on it, as a browser says it in the corner of
    the window. Chromium's own status bar is off (WebViewPreviewHost) and would be wrong if it
    were on: it resolves a relative link against the shell's address rather than the document's
    folder, and Edge draws it in Edge's theme. So the readout is drawn here, from the href as the
    author wrote it - "guide/setup.md#install" says more than the internal address it becomes
    when clicked - with escapes decoded, as a browser decodes them.

    It sits in the preview pane's bottom-left corner and moves to the bottom-right when the
    pointer comes near it, which is what a browser does so the readout never covers the link.
  */
  var hoveredLink = null;

  function linkStatusText(href) {
    try { return decodeURI(href); } catch (err) { return href; }
  }

  function placeLinkStatus(clientX, clientY) {
    var pane = els.previewPane.getBoundingClientRect();
    var status = els.linkStatus;
    var width = status.offsetWidth;
    var height = status.offsetHeight;
    var top = pane.bottom - height - 4;

    var nearLeft = clientY > top - 12 && clientX < pane.left + 4 + width + 12;
    status.style.left = (nearLeft ? pane.right - width - 4 : pane.left + 4) + 'px';
    status.style.top = top + 'px';
  }

  function showLinkStatus(anchor, e) {
    hoveredLink = anchor;
    els.linkStatus.textContent = linkStatusText(anchor.getAttribute('href'));
    els.linkStatus.style.maxWidth = Math.max(els.previewPane.clientWidth - 8, 0) * 0.66 + 'px';
    placeLinkStatus(e.clientX, e.clientY);
    els.linkStatus.classList.add('is-visible');
  }

  function hideLinkStatus() {
    if (!hoveredLink) { return; }

    hoveredLink = null;
    els.linkStatus.classList.remove('is-visible');
  }

  els.preview.addEventListener('mouseover', function (e) {
    var anchor = e.target.closest ? e.target.closest('a[href]') : null;

    if (!anchor) { hideLinkStatus(); return; }
    if (anchor !== hoveredLink) { showLinkStatus(anchor, e); }
  });

  els.preview.addEventListener('mousemove', function (e) {
    if (hoveredLink) { placeLinkStatus(e.clientX, e.clientY); }
  });

  els.preview.addEventListener('mouseleave', hideLinkStatus);

  // --- applying a render ---------------------------------------------------

  /*
    The render applyPreviewHtml last started, settled or not. Read by requestRenderSettled, for a
    host that asks for a document's output the moment it has opened it.
  */
  var lastRender = Promise.resolve();

  /*
    incomingLine: given only when the HTML is a different document's, brought up in its tab -
    the line that tab's preview had at its top when it was last shown. Without it the anchor
    would be read off the article still on screen, which is the outgoing document's, and the
    incoming tab would land at the outgoing one's line. With sync on in split view the source
    places the preview anyway; it is sync off and preview view that go by the line.
  */
  function applyPreviewHtml(html, resetScroll, incomingLine) {
    if (html === state.lastHtml) { return Promise.resolve(); }

    var realign = typeof incomingLine === 'number';

    // Anchor on the source line at the top of the viewport so the preview does not
    // jump while the user is typing further down the document.
    var anchorLine = resetScroll ? 0 : realign ? incomingLine : previewTopLine();

    state.lastHtml = html;
    els.preview.innerHTML = html;
    state.lineMapDirty = true;

    // The comment marks went with the old markup, and wait for this render to finish before
    // they are drawn again. See applyCommentMarks.
    var generation = ++state.renderGeneration;
    hideCommentButton();

    // The link it named went with the old markup, and a pointer that has not moved sends no
    // mouseout to say so.
    hideLinkStatus();

    // The picture it sat over went with the old markup; the next mouseover places it again.
    hideImageHint();

    wrapWideTables();
    rewriteRelativeUrls();
    applyChangedPictures();
    markBlockedMedia();

    // The code blocks' Copy icons stand beside the article, so they are placed again now, and
    // once more when diagrams, math and highlighting have settled.
    placeCodeCopies();

    // Now rather than when the render settles, so the bar does not blink off with every
    // keystroke while diagrams and math are still being drawn.
    restoreActiveBlock();

    if (resetScroll) {
      els.previewPane.scrollTop = 0;
    }

    lastRender =Promise.all([renderDiagrams(), renderMath(), highlightCode()]).then(function () {
      buildLineMap();
      scheduleBookmarkRail();
      placeCodeCopies();

      if (generation === state.renderGeneration) {
        state.renderSettled = generation;
        applyCommentMarks();
      }

      if (resetScroll) {
        els.previewPane.scrollTop = 0;
        return;
      }

      /*
        Following scrolling, an edit keeps the preview where it was, as with sync off, and then
        nudges: placing it afresh would throw away the nudge on every keystroke. A tab being
        brought up is placed afresh, because anchorLine was read off the document being left.
      */
      if (followsScrolling() && !realign) {
        beginSync('source');
        scrollPreviewToLine(anchorLine);
        keepCaretInPreview();
      } else if (state.scrollSync && state.viewMode === 'SideBySide') {
        syncEditorToPreview();
      } else {
        beginSync('source');
        scrollPreviewToLine(anchorLine);
      }
    });

    return lastRender;
  }

  // --------------------------------------------------------- review comments

  /*
    A reviewer selects a passage in the preview and attaches a comment to it. The host keeps the
    comments - see ReviewSession - and pushes them here with setReview; this side draws them,
    reads new selections, and builds the page Share writes.

    Everything here is anchored to a block and a character range in that block's text, never to
    DOM nodes: the preview is thrown away and rebuilt on every render, so the marks are redrawn
    from the anchors each time a render settles. "The block's text" is the text nodes under it
    with two exclusions, and the same walker is used to take an anchor and to put one back, so
    the two can never disagree about where character 40 is:

      - a heading's number, which Marqora writes into the render rather than the source and
        which the reader can switch on or off mid-review;
      - KaTeX's hidden MathML copy of each equation, which is text nobody sees.

    A comment's number is generated content (see app.css), never a text node, for the same
    reason: text in a mark would be text in the block.

    A diagram is the exception to "a character range". Mermaid's drawing has no text to select,
    so a comment on one is about the whole diagram: its anchor is the fence's line and index with
    no range, and it is drawn as an empty mark - a numbered badge - in the diagram's corner rather
    than around any words. Being a mark, it is hovered, clicked, revealed and unwrapped by
    everything below that handles the others.
  */

  var COMMENT_SKIP = '.mq-heading-number, .katex-mathml';
  var COMMENT_UNSUPPORTED = 'svg, img, video, iframe, .katex, pre.mermaid, .mq-blocked-media';
  var INLINE_TAGS = /^(A|ABBR|B|BDI|BDO|CITE|CODE|DEL|DFN|EM|I|INS|KBD|MARK|Q|S|SAMP|SMALL|SPAN|STRONG|SUB|SUP|U|VAR)$/;

  /// Which render of the preview is the latest, and which one has finished drawing.
  state.renderGeneration = 0;
  state.renderSettled = 0;

  function activeReview() {
    var tab = state.activeTabId ? state.tabs[state.activeTabId] : null;
    return tab && tab.review && tab.review.active ? tab.review : null;
  }

  /// The innermost block element holding a node, or null outside the preview.
  function commentBlockOf(node) {
    var element = node && (node.nodeType === 1 ? node : node.parentElement);
    var block = element ? element.closest('[data-src-line]') : null;

    return block && els.preview.contains(block) ? block : null;
  }

  function commentTextNodes(block) {
    var walker = document.createTreeWalker(block, NodeFilter.SHOW_TEXT, {
      acceptNode: function (node) {
        return node.parentElement && node.parentElement.closest(COMMENT_SKIP)
          ? NodeFilter.FILTER_REJECT
          : NodeFilter.FILTER_ACCEPT;
      }
    });

    var nodes = [];
    for (var node = walker.nextNode(); node; node = walker.nextNode()) { nodes.push(node); }

    return nodes;
  }

  function commentBlockText(block) {
    return commentTextNodes(block).map(function (node) { return node.nodeValue; }).join('');
  }

  /// Where a DOM position falls in the block's text, counted the way commentTextNodes counts.
  function commentOffset(block, container, offset) {
    var point = document.createRange();
    point.setStart(container, offset);
    point.collapse(true);

    var nodes = commentTextNodes(block);
    var total = 0;

    for (var i = 0; i < nodes.length; i++) {
      var node = nodes[i];

      if (node === container) { return total + offset; }

      // The first text node wholly after the point: the point sits in front of it.
      if (point.comparePoint(node, 0) > 0) { return total; }

      total += node.nodeValue.length;
    }

    return total;
  }

  /*
    Reads the preview's selection as an anchor, or says why it cannot be one.

    One block only: an anchor names a single block, and a comment across two paragraphs could
    not be put back beside its words in the source either. The exception is the one the mouse
    makes by itself - a triple-click selects a paragraph by ending at the very start of the
    next block - which is pulled back to the end of the first.
  */
  function readCommentSelection() {
    var selection = window.getSelection();

    if (!selection || selection.rangeCount === 0 || selection.isCollapsed) { return { problem: 'none' }; }

    var range = selection.getRangeAt(0);
    if (!els.preview.contains(range.commonAncestorContainer)) { return { problem: 'none' }; }

    var block = commentBlockOf(range.startContainer);
    var endBlock = commentBlockOf(range.endContainer);
    var endContainer = range.endContainer;
    var endOffset = range.endOffset;

    if (block && endBlock && block !== endBlock
        && commentOffset(endBlock, endContainer, endOffset) === 0) {
      // A list item with a list inside it: the end is already in this item's text, at the
      // point its nested list begins, so only the block it is counted against changes.
      if (!block.contains(endBlock)) {
        var whole = document.createRange();
        whole.selectNodeContents(block);
        endContainer = whole.endContainer;
        endOffset = whole.endOffset;
      }

      endBlock = block;
    }

    if (!block || block !== endBlock) { return { problem: 'multiBlock' }; }

    var probe = document.createRange();
    probe.setStart(range.startContainer, range.startOffset);
    probe.setEnd(endContainer, endOffset);

    var start = commentOffset(block, range.startContainer, range.startOffset);
    var end = commentOffset(block, endContainer, endOffset);

    // Inside a comment already: that comment is what the reader is pointing at. A diagram's
    // badge has no text and no place in the block's, so it is never what a selection is in.
    var marks = block.querySelectorAll('mark.mq-comment:not(.mq-diagram-comment)');
    for (var i = 0; i < marks.length; i++) {
      var markStart = commentOffset(block, marks[i], 0);
      var markEnd = markStart + marks[i].textContent.length;

      if (start >= markStart && end <= markEnd) {
        return { activate: marks[i].getAttribute('data-comment') };
      }

      if (start < markEnd && end > markStart) { return { problem: 'overlap' }; }
    }

    var unsupported = block.closest(COMMENT_UNSUPPORTED) ? [block] : block.querySelectorAll(COMMENT_UNSUPPORTED);
    for (var j = 0; j < unsupported.length; j++) {
      if (probe.intersectsNode(unsupported[j])) { return { problem: 'unsupported' }; }
    }

    var text = commentBlockText(block);

    // Whitespace at either end is where the drag happened to stop, not what was meant.
    while (start < end && /\s/.test(text.charAt(start))) { start++; }
    while (end > start && /\s/.test(text.charAt(end - 1))) { end--; }

    if (end <= start) { return { problem: 'none' }; }

    var line = Number(block.getAttribute('data-src-line'));
    var siblings = els.preview.querySelectorAll('[data-src-line="' + line + '"]');

    return {
      line: line,
      index: Array.prototype.indexOf.call(siblings, block),
      start: start,
      end: end,
      quote: text.slice(start, end)
    };
  }

  /// Asks the host to start a comment on the selection. The Comment button, and Ctrl+Shift+M.
  // quiet: said nothing when there is no selection to take, rather than a problem - Start
  // Commenting asks this way, taking a selection the reader already had and not asking for one.
  function requestComment(quiet) {
    hideCommentButton();

    if (!activeReview()) {
      if (quiet) { return; }
      post('commentRequested', { documentId: state.activeTabId, problem: 'inactive' });
      return;
    }

    var read = readCommentSelection();

    if (quiet && (read.problem || read.activate)) { return; }

    if (read.activate) {
      post('commentActivated', { documentId: state.activeTabId, id: read.activate });
      return;
    }

    read.documentId = state.activeTabId;
    post('commentRequested', read);

    // Taken, so let go of it. The passage is about to wear its comment mark, and a selection
    // left over it would be clipped by the new mark into a stray piece of highlighted text.
    if (!read.problem) {
      var selection = window.getSelection();
      if (selection) { selection.removeAllRanges(); }
    }
  }

  /// A diagram a comment can be put on - drawn, so not one mermaid could not parse - or null.
  function commentableDiagram(node) {
    var element = node && (node.nodeType === 1 ? node : node.parentElement);
    var diagram = element && element.closest ? element.closest('pre.mermaid[data-mq-diagram]') : null;

    return diagram && els.preview.contains(diagram) && diagram.querySelector('svg') ? diagram : null;
  }

  /// The anchor for a comment on the whole of a diagram. Its type is read from the source by the host.
  function readDiagramAnchor(diagram) {
    if (!diagram) { return { problem: 'none' }; }

    var line = Number(diagram.getAttribute('data-src-line'));
    var siblings = els.preview.querySelectorAll('[data-src-line="' + line + '"]');

    return {
      kind: 'diagram',
      line: line,
      index: Array.prototype.indexOf.call(siblings, diagram),
      start: 0,
      end: 0,
      quote: ''
    };
  }

  /// Asks the host to start a comment on a diagram. The diagram's Comment button, and its menu.
  function requestDiagramComment(diagram) {
    hideCommentButton();

    if (!activeReview()) {
      post('commentRequested', { documentId: state.activeTabId, problem: 'inactive' });
      return;
    }

    var read = readDiagramAnchor(commentableDiagram(diagram));
    read.documentId = state.activeTabId;
    post('commentRequested', read);
  }

  // Takes a comment's marks out, putting its text back as it was.
  function unwrapCommentMarks(root, selector) {
    var marks = root.querySelectorAll(selector || 'mark.mq-comment');
    var parents = [];

    for (var i = 0; i < marks.length; i++) {
      var mark = marks[i];
      var parent = mark.parentNode;

      while (mark.firstChild) { parent.insertBefore(mark.firstChild, mark); }
      parent.removeChild(mark);

      if (parents.indexOf(parent) < 0) { parents.push(parent); }
    }

    // Rejoins the text nodes a mark split, so the next pass walks what a fresh render would.
    parents.forEach(function (parent) { parent.normalize(); });

    // A diagram whose badges have all gone is put back as mermaid drew it.
    var holders = root.querySelectorAll('.mq-diagram-comments');

    for (var h = 0; h < holders.length; h++) {
      if (holders[h].querySelector('mark')) { continue; }

      holders[h].parentNode.classList.remove('mq-commented');
      holders[h].parentNode.removeChild(holders[h]);
    }

    return root;
  }

  /// A copy of the markup with no comment in it: every export and copy but the review page.
  function withoutCommentMarks(root) {
    return unwrapCommentMarks(root);
  }

  function wrapCommentRange(block, start, end, comment) {
    var nodes = commentTextNodes(block);
    var segments = [];
    var position = 0;

    for (var i = 0; i < nodes.length; i++) {
      var nodeStart = position;
      var nodeEnd = position + nodes[i].nodeValue.length;
      position = nodeEnd;

      if (nodeEnd <= start || nodeStart >= end) { continue; }

      segments.push({ node: nodes[i], from: Math.max(start, nodeStart) - nodeStart, to: Math.min(end, nodeEnd) - nodeStart });
    }

    // Never into an equation or a diagram. A selection there is refused before it becomes a
    // comment, but placeComment's search by quote could still land on the same words inside
    // one; better unplaced than drawn through KaTeX's markup.
    for (var k = 0; k < segments.length; k++) {
      if (segments[k].node.parentElement && segments[k].node.parentElement.closest(COMMENT_UNSUPPORTED)) { return false; }
    }

    var marks = [];

    segments.forEach(function (segment) {
      var target = segment.node;

      // Whitespace between list items or table rows is not somewhere a mark can go.
      if (!target.nodeValue.slice(segment.from, segment.to).trim()
          && /^(UL|OL|TABLE|THEAD|TBODY|TR)$/.test(target.parentNode.nodeName)) {
        return;
      }

      if (segment.to < target.nodeValue.length) { target.splitText(segment.to); }
      if (segment.from > 0) { target = target.splitText(segment.from); }

      var mark = document.createElement('mark');
      mark.className = comment.draft ? 'mq-comment mq-comment-draft' : 'mq-comment';
      mark.setAttribute('data-comment', comment.id);
      markCommentType(mark, comment);
      target.parentNode.insertBefore(mark, target);
      mark.appendChild(target);
      marks.push(mark);
    });

    if (marks.length > 0 && comment.number) {
      marks[marks.length - 1].setAttribute('data-n', String(comment.number));
    }

    return marks.length > 0;
  }

  /*
    A comment's type, on the element that shows it: data-type for the stylesheet, which colors the
    number by it, and the label as the tooltip, so the type is named in words and never told by
    color alone. The host sends both; this side names no type of its own.
  */
  //
  // The color reaches the stylesheet as --mq-comment-color, pointed at the type's own property,
  // which setTheme fills: one rule in app.css reads it, and no type is named there either.
  function markCommentType(element, comment) {
    if (!comment.type) { return; }

    element.setAttribute('data-type', comment.type);
    element.style.setProperty('--mq-comment-color', 'var(--mq-comment-' + comment.type + ')');
    if (comment.typeLabel) { element.title = comment.typeLabel; }
  }

  /*
    Puts one comment back. The block it was taken from first, checked by its text; then any block
    on that line whose text still says the same thing there; then the first place on the line the
    quote appears at all. The last is what keeps a comment through a heading number switched on
    mid-review, which moves every offset in the heading.
  */
  function placeComment(comment) {
    if (comment.kind === 'diagram') { return placeDiagramComment(comment); }

    var candidates = Array.prototype.slice.call(
      els.preview.querySelectorAll('[data-src-line="' + comment.line + '"]'));

    if (candidates.length === 0) { return false; }

    var preferred = candidates[comment.index];
    if (preferred) { candidates = [preferred].concat(candidates.filter(function (c) { return c !== preferred; })); }

    for (var i = 0; i < candidates.length; i++) {
      if (commentBlockText(candidates[i]).slice(comment.start, comment.end) === comment.quote) {
        return wrapCommentRange(candidates[i], comment.start, comment.end, comment);
      }
    }

    for (var j = 0; j < candidates.length; j++) {
      var at = commentBlockText(candidates[j]).indexOf(comment.quote);
      if (at >= 0) { return wrapCommentRange(candidates[j], at, at + comment.quote.length, comment); }
    }

    return false;
  }

  /*
    Puts a comment on a whole diagram back: the element it was taken from if that is still a
    drawn diagram, else the first drawn diagram on its line. Its badge joins any others in the
    diagram's corner, in the order the comments arrive, which is reading order.
  */
  function placeDiagramComment(comment) {
    var all = els.preview.querySelectorAll('[data-src-line="' + comment.line + '"]');
    var diagram = commentableDiagram(all[comment.index]);

    for (var i = 0; !diagram && i < all.length; i++) { diagram = commentableDiagram(all[i]); }
    if (!diagram) { return false; }

    var holder = diagram.querySelector(':scope > .mq-diagram-comments');

    if (!holder) {
      holder = document.createElement('span');
      holder.className = 'mq-diagram-comments';
      diagram.insertBefore(holder, diagram.firstChild);
    }

    diagram.classList.add('mq-commented');

    var mark = document.createElement('mark');
    mark.className = 'mq-comment mq-diagram-comment' + (comment.draft ? ' mq-comment-draft' : '');
    mark.setAttribute('data-comment', comment.id);
    markCommentType(mark, comment);
    mark.title = comment.typeLabel ? comment.typeLabel + ' comment on this diagram' : 'Comment on this diagram';
    if (comment.number) { mark.setAttribute('data-n', String(comment.number)); }
    holder.appendChild(mark);

    return true;
  }

  /*
    Redraws the active tab's comments from scratch. Idempotent: it takes every mark out first,
    so running it twice - a setReview landing just as a render settles - draws each comment once.

    It waits for a render to finish. Marks put in while KaTeX's auto-render is still to run can
    split a \( ... \) across text nodes, and the equation would never be recognized.
  */
  function applyCommentMarks() {
    if (state.renderSettled !== state.renderGeneration) { return; }

    unwrapCommentMarks(els.preview);

    var review = activeReview();
    if (!review) { return; }

    var missing = [];

    review.comments.forEach(function (comment) {
      if (!placeComment(comment)) { missing.push(comment.id); }
    });

    if (missing.length > 0) {
      report('info', 'Could not place ' + missing.length + ' comment(s) in the preview', missing.join(','));
    }

    // Every draw, an empty list included: the host marks the cards that are not on the page,
    // and a review resumed from a page is where an anchor is most likely to have moved.
    post('commentsPlaced', { documentId: state.activeTabId, missing: missing });
  }

  // ------------------------------------------------------- the Comment button

  var commentButton = document.createElement('button');
  commentButton.type = 'button';
  commentButton.className = 'mq-comment-button';
  commentButton.textContent = 'Add comment';
  commentButton.title = 'Comment on the selection (Ctrl+Shift+M)';
  commentButton.hidden = true;
  document.body.appendChild(commentButton);

  // Pressing the button must not take the selection it is about to comment on.
  commentButton.addEventListener('mousedown', function (e) { e.preventDefault(); });
  commentButton.addEventListener('click', function (e) {
    e.preventDefault();

    if (buttonDiagram) {
      requestDiagramComment(buttonDiagram);
    } else {
      requestComment();
    }
  });

  /// The diagram the button is offering a comment on, or null when it is about a selection.
  var buttonDiagram = null;

  function hideCommentButton() {
    commentButton.hidden = true;
    buttonDiagram = null;
  }

  /// Shows the button above a selection that could become a comment, and hides it otherwise.
  function updateCommentButton() {
    if (!activeReview()) { hideCommentButton(); return; }

    var read = readCommentSelection();

    // No selection to offer: a diagram's button, if the pointer is on one, stays.
    if (read.problem || read.activate) {
      if (!buttonDiagram) { hideCommentButton(); }
      return;
    }

    buttonDiagram = null;
    commentButton.textContent = 'Add comment';
    commentButton.title = 'Comment on the selection (Ctrl+Shift+M)';

    var selection = window.getSelection();
    var rects = selection.getRangeAt(0).getClientRects();
    var first = rects.length > 0 ? rects[0] : selection.getRangeAt(0).getBoundingClientRect();
    var pane = els.previewPane.getBoundingClientRect();

    commentButton.hidden = false;

    var width = commentButton.offsetWidth;
    var height = commentButton.offsetHeight;
    var left = Math.min(Math.max(first.left, pane.left + 4), pane.right - width - 4);
    var top = first.top - height - 6;

    // No room above: below the line instead.
    if (top < pane.top + 4) { top = first.bottom + 6; }

    commentButton.style.left = left + 'px';
    commentButton.style.top = top + 'px';
  }

  els.preview.addEventListener('mouseup', function () {
    // After the click has settled the selection, not while it still might.
    window.setTimeout(updateCommentButton, 0);
  });

  els.preview.addEventListener('keyup', function (e) {
    if (e.shiftKey || e.key === 'Shift') { updateCommentButton(); }
  });

  document.addEventListener('selectionchange', function () {
    var selection = window.getSelection();
    if (!buttonDiagram && (!selection || selection.isCollapsed)) { hideCommentButton(); }
  });

  els.previewPane.addEventListener('scroll', hideCommentButton, { passive: true });

  /*
    Over a diagram, the same button offers a comment on the whole of it, in the diagram's
    bottom-right corner - clear of the "Double-click to open" hint at the top right and of the
    comment badges at the top left. Not while text is selected: that button is about the
    selection, and the pointer passing over a diagram on the way to it must not take it away.

    On mousemove rather than mouseover, so a pointer still over a diagram after a scroll (which
    hides the button) brings it back with the next movement.
  */
  function showDiagramCommentButton(diagram) {
    if (buttonDiagram === diagram && !commentButton.hidden) { return; }

    buttonDiagram = diagram;
    commentButton.textContent = 'Comment on diagram';
    commentButton.title = 'Comment on the whole diagram';
    commentButton.hidden = false;

    var box = diagram.getBoundingClientRect();
    var pane = els.previewPane.getBoundingClientRect();
    var width = commentButton.offsetWidth;
    var height = commentButton.offsetHeight;

    // Kept on screen when the diagram's corner is not: a tall diagram scrolled half out of view.
    var left = Math.min(box.right, pane.right) - width - 10;
    var top = Math.min(box.bottom, pane.bottom) - height - 10;

    commentButton.style.left = Math.max(left, pane.left + 4) + 'px';
    commentButton.style.top = Math.max(top, Math.max(box.top, pane.top) + 4) + 'px';
  }

  els.preview.addEventListener('mousemove', function (e) {
    if (!activeReview()) { return; }

    var selection = window.getSelection();
    if (selection && !selection.isCollapsed && !buttonDiagram) { return; }

    var diagram = commentableDiagram(e.target);

    if (diagram) {
      showDiagramCommentButton(diagram);
    } else if (buttonDiagram) {
      hideCommentButton();
    }
  });

  els.preview.addEventListener('mouseleave', function (e) {
    if (buttonDiagram && e.relatedTarget !== commentButton) { hideCommentButton(); }
  });

  commentButton.addEventListener('mouseleave', function (e) {
    if (buttonDiagram && !(e.relatedTarget && buttonDiagram.contains(e.relatedTarget))) { hideCommentButton(); }
  });

  /*
    Hover pairs a comment in the page with its card in the sidebar, both ways, as the shared
    page pairs a highlight with its margin note. The page says which comment the pointer is on -
    only when that changes, so moving across one comment is one message - and the sidebar asks
    for a comment to be lit while the pointer is over its card.
  */
  var hoveredComment = null;

  function reportHoveredComment(id) {
    if (id === hoveredComment) { return; }

    hoveredComment = id;
    post('commentHovered', { documentId: state.activeTabId, id: id || '' });
  }

  // The comment is lit whole, every segment of it, rather than by CSS :hover - which lights only
  // the segment under the pointer, and a comment across bold or code words is several segments.
  els.preview.addEventListener('mouseover', function (e) {
    var mark = activeReview() && e.target.closest ? e.target.closest('mark.mq-comment') : null;
    var id = mark ? mark.getAttribute('data-comment') : null;

    if (id !== hoveredComment) { lightComment(id); }
    reportHoveredComment(id);
  });

  els.preview.addEventListener('mouseleave', function () {
    if (hoveredComment) { lightComment(null); }
    reportHoveredComment(null);
  });

  /*
    A double-click anywhere in a comment opens it for editing in the sidebar. The browser's own
    double-click selects the word under the pointer, which would leave a stray selection over
    the comment and offer Add comment for text already commented on, so that is undone first.
  */
  els.preview.addEventListener('dblclick', function (e) {
    var mark = activeReview() && e.target.closest ? e.target.closest('mark.mq-comment') : null;
    if (!mark) { return; }

    e.preventDefault();

    var selection = window.getSelection();
    if (selection) { selection.removeAllRanges(); }
    hideCommentButton();

    post('commentEditRequested', { documentId: state.activeTabId, id: mark.getAttribute('data-comment') });
  });

  function lightComment(id) {
    var lit = els.preview.querySelectorAll('mark.mq-comment-hot');
    for (var i = 0; i < lit.length; i++) { lit[i].classList.remove('mq-comment-hot'); }

    if (!id) { return; }

    var marks = els.preview.querySelectorAll('mark.mq-comment[data-comment="' + CSS.escape(id) + '"]');
    for (var j = 0; j < marks.length; j++) { marks[j].classList.add('mq-comment-hot'); }
  }

  /// Brings a comment into view and flashes it, for a click on its card in the sidebar.
  function revealComment(id) {
    var marks = els.preview.querySelectorAll('mark.mq-comment[data-comment="' + CSS.escape(id) + '"]');
    if (marks.length === 0) { return; }

    marks[0].scrollIntoView({ behavior: 'smooth', block: 'center' });

    Array.prototype.forEach.call(marks, function (mark) { mark.classList.add('mq-comment-flash'); });
    window.setTimeout(function () {
      Array.prototype.forEach.call(marks, function (mark) { mark.classList.remove('mq-comment-flash'); });
    }, 900);
  }

  // ----------------------------------------------------------- the review page

  /*
    Where a comment's note goes in the page Share writes.

    Beside the passage, as a float into the margin - but not literally beside the mark. A note
    inside a link would become part of the link, and one inside bold text would be bold, so it
    goes after the outermost inline element holding the mark. A float cannot leave a table cell
    or a code block at all, so a note there is hosted just before the table or block instead.
  */
  function placeNote(mark, note) {
    var host = mark.closest('.mq-table-scroll') || mark.closest('table') || mark.closest('pre');

    if (host) {
      var holder = document.createElement('div');
      holder.className = 'mq-note-host';
      holder.appendChild(note);
      host.parentNode.insertBefore(holder, host);
      return;
    }

    var block = mark.closest('[data-src-line]');
    var node = mark;

    while (node.parentElement && node.parentElement !== block && INLINE_TAGS.test(node.parentElement.nodeName)) {
      node = node.parentElement;
    }

    node.parentNode.insertBefore(note, node.nextSibling);
  }

  // The note's words arrive as HTML from CommentMarkup.ToHtml on the host - encoded there, with
  // its five styles already turned into elements - so the markup has one reader, not two.
  //
  // The note carries its type for the page's filter and colors, and - only when the page holds
  // more than one type, which the host decides - the type's label as a small pill after the
  // number. On a page that is all Info, a pill on every note would tell nobody anything.
  function buildNote(entry) {
    var number = entry.number;
    var note = document.createElement('span');
    note.className = 'mq-sidenote';
    note.id = 'mq-note-' + number;
    if (entry.type) { note.setAttribute('data-type', entry.type); }

    var back = document.createElement('a');
    back.className = 'mq-sidenote-number';
    back.href = '#mq-mark-' + number;
    back.textContent = String(number);
    note.appendChild(back);

    var after = back;

    if (entry.showLabel && entry.typeLabel) {
      var label = document.createElement('span');
      label.className = 'mq-type-label';
      label.textContent = entry.typeLabel;
      note.appendChild(label);
      after = label;
    }

    after.insertAdjacentHTML('afterend', String(entry.html || ''));

    return note;
  }

  /// The type on a page's comment reference or pill, as markCommentType puts it on a mark.
  function typeReference(reference, entry) {
    if (!entry.type) { return; }

    reference.setAttribute('data-type', entry.type);
    if (entry.typeLabel) { reference.title = entry.typeLabel; }
  }

  /*
    The preview as the reviewer sees it, made into the body of the review page: drafts dropped,
    each comment's number a link to its note, each note placed in the margin.

    Built from a copy, so the live preview is untouched. Refused - an empty answer - for any
    document but the one on screen, because the live preview is the only one there is.

    Every comment it finds a mark for has its id pushed onto placed, so the host's summary can
    say which ones the margin does not carry.
  */
  function buildReviewHtml(documentId, notes, placed) {
    if (documentId !== state.activeTabId || !activeReview()) { return ''; }

    var clone = outputMarkup(withoutBlockedChips(els.preview));

    unwrapCommentMarks(clone, 'mark.mq-comment-draft');

    notes.forEach(function (entry) {
      var marks = clone.querySelectorAll('mark.mq-comment[data-comment="' + CSS.escape(entry.id) + '"]');
      if (marks.length === 0) { return; }

      if (placed) { placed.push(entry.id); }

      var number = entry.number;

      var diagram = marks[0].closest('pre.mermaid');
      if (diagram) {
        pageDiagramComment(diagram, marks[0], entry);
        return;
      }

      Array.prototype.forEach.call(marks, function (mark) {
        mark.removeAttribute('data-n');
        mark.removeAttribute('data-comment');
        mark.setAttribute('data-note', String(number));
      });

      marks[0].id = 'mq-mark-' + number;

      var last = marks[marks.length - 1];
      var reference = document.createElement('a');
      reference.className = 'mq-comment-ref';
      reference.href = '#mq-note-' + number;
      reference.textContent = String(number);
      typeReference(reference, entry);
      last.appendChild(reference);

      placeNote(last, buildNote(entry));
    });

    // Anything still carrying a comment id was not in the list the host sent: not a comment.
    unwrapCommentMarks(clone, 'mark.mq-comment[data-comment]');

    // That took the outline off every diagram whose badges moved out; the ones with numbers
    // above them are the ones with comments.
    Array.prototype.forEach.call(clone.querySelectorAll('.mq-diagram-refs'), function (refs) {
      if (refs.nextElementSibling) { refs.nextElementSibling.classList.add('mq-commented'); }
    });

    return clone.innerHTML;
  }

  /*
    A comment on a whole diagram, in the page. Its number moves out of the diagram to a row just
    above it, because the page wraps each diagram in a link that opens it on its own (see
    DiagramViewer), and a link inside a link is not markup a browser keeps - it would close the
    outer one early. The note floats into the margin from just before that row, as one hosted
    before a table does.
  */
  function pageDiagramComment(diagram, mark, entry) {
    var number = entry.number;
    var refs = diagram.previousElementSibling;

    if (!refs || !refs.classList.contains('mq-diagram-refs')) {
      refs = document.createElement('div');
      refs.className = 'mq-diagram-refs';
      diagram.parentNode.insertBefore(refs, diagram);
    }

    mark.removeAttribute('data-n');
    mark.removeAttribute('data-comment');
    mark.removeAttribute('title');
    mark.setAttribute('data-note', String(number));
    mark.id = 'mq-mark-' + number;
    if (entry.typeLabel) { mark.title = entry.typeLabel; }

    var reference = document.createElement('a');
    reference.className = 'mq-comment-ref';
    reference.href = '#mq-note-' + number;
    reference.textContent = 'Comment ' + number;
    mark.appendChild(reference);
    refs.appendChild(mark);

    var holder = document.createElement('div');
    holder.className = 'mq-note-host';
    holder.appendChild(buildNote(entry));
    refs.parentNode.insertBefore(holder, refs);
  }

  // ------------------------------------------------------ active block cue

  var activeBlock = null;
  var activeLine = -1;

  /*
    The block a source line belongs to: the last one, in document order, starting at or before
    it. Where blocks nest and start on the same line, the innermost one wins: a list's first line
    is its first item's, a quote's is its first paragraph's, and a table's header line is the
    header row's. buildLineMap does the opposite and keeps the outermost, which is right for
    scrolling and was wrong here: the bar ran the height of a whole list or sublist with the
    caret on its first line, and that line never had the bar to itself.

    A table cell is never chosen: every cell of a row starts on the row's line, and the row is
    the block a reader sees.

    Read from the attributes alone rather than through lineMap, which measures every block.
    This runs the moment a new render lands, before its diagrams have a size, and it has no use
    for a position - only for which element it is.
  */
  function blockForLine(zeroBasedLine) {
    var nodes = els.preview.querySelectorAll('[data-src-line]');
    var chosen = null;
    var lastLine = -1;

    for (var i = 0; i < nodes.length; i++) {
      var node = nodes[i];
      var line = parseInt(node.getAttribute('data-src-line'), 10);
      if (!isFinite(line) || line < lastLine) { continue; }
      if (line > zeroBasedLine) { break; }
      if (node.tagName === 'TD' || node.tagName === 'TH') { continue; }

      // On the same line, only a block inside the chosen one takes over from it.
      if (line === lastLine && !(chosen && chosen.contains(node))) { continue; }

      chosen = node;
      lastLine = line;
    }

    return chosen;
  }

  function highlightActiveBlock(zeroBasedLine) {
    if (state.viewMode !== 'SideBySide') { return; }

    activeBlock = blockForLine(zeroBasedLine);
    activeLine = zeroBasedLine;
    placeCaretBar();
  }

  /*
    The bar is one element beside the article, not a decoration on the block it marks.

    It used to be each block's own ::before, and that kept failing in the same way: a pseudo-
    element is clipped by any scrolling box it sits in, its own included, and the bar hangs out
    to the left of its block. A fence's <pre> scrolls sideways, and so does the wrapper around a
    wide table, so the caret in either lost the bar altogether. Headings had to move it to
    ::after because their ::before holds the number, and a table row could not have one at all.
    Standing outside the article, the bar cannot be clipped, and it never reaches an export,
    which is built from the article alone.

    Measured rather than laid out, so anything that moves the block has to move the bar: the
    caret, a render, and the ResizeObserver on the article, which sees pictures arriving,
    diagrams drawn, a zoom step and the pane changing width.
  */
  function placeCaretBar() {
    var bar = els.caretBar;
    var block = activeBlock;

    if (!bar) { return; }

    if (!block || !block.isConnected || state.viewMode !== 'SideBySide') {
      bar.hidden = true;
      return;
    }

    var pane = els.previewPane;
    var paneBox = pane.getBoundingClientRect();
    var bodyEm = parseFloat(window.getComputedStyle(els.preview).fontSize) || 15.5;

    // A fence's line is on its <code>; the <pre> is the box a reader sees.
    var box = block.tagName === 'CODE' && block.parentElement && block.parentElement.tagName === 'PRE'
      ? block.parentElement
      : block;

    // A table row's left edge moves as a wide table scrolls sideways, so the scroll is added
    // back: the bar stays beside the table's left edge as it was before the scroll.
    var rect = box.getBoundingClientRect();
    var x = rect.left;
    var wrapper = box.tagName === 'TR' ? box.closest('.mq-table-scroll') : null;
    if (wrapper) { x += wrapper.scrollLeft; }

    // A list item's bullet, number or checkbox hangs out to the left of its text, in the space
    // the bar would stand in. So an item, and any block directly inside one, is measured from
    // the left edge of its list, which is outside all three: the bar keeps the same distance
    // from a list, at any depth, as it does from a paragraph.
    var item = box.tagName === 'LI' ? box : box.parentElement;
    if (item && item.tagName === 'LI' && item.parentElement) {
      x = item.parentElement.getBoundingClientRect().left;
    }

    var reach = 0.26 * bodyEm;
    var top = rect.top - reach;
    var bottom = rect.bottom + reach;

    var row = codeRowRect(block, activeLine);
    if (row) {
      top = row.top;
      bottom = row.bottom;
    }

    /*
      Never shorter than a line of text, centered on its block. A horizontal rule is a pixel
      tall, and the bar beside it was a nub that read as a speck rather than a mark; the rule's
      own margins leave room for a line's height either side of it. A line of code is left
      its own height, which is a little less, so the bar does not spill onto its neighbors.
    */
    var shortest = (parseFloat(window.getComputedStyle(els.preview).lineHeight) || 1.68 * bodyEm);
    if (!row && bottom - top < shortest) {
      var middle = (top + bottom) / 2;
      top = middle - shortest / 2;
      bottom = middle + shortest / 2;
    }

    bar.style.left = (x - paneBox.left + pane.scrollLeft - 1.5 * bodyEm) + 'px';
    bar.style.top = (top - paneBox.top + pane.scrollTop) + 'px';
    bar.style.height = (bottom - top) + 'px';
    bar.hidden = false;
  }

  /*
    The one row of a code block the caret is on, or null for the whole block.

    A code block is the one place a source line is exactly one line on screen: the code never
    wraps, and each line of it is a row of the same height. Everywhere else the bar marks the
    whole block - a paragraph's source lines do not survive being wrapped - and a list item and
    a table row already are blocks of their own.

    A fence starts on its opening line, so its first row is the line after; an indented block
    has no fence and starts on its first row. The fence lines themselves, and the blank lines
    below the block, mark the whole of it.
  */
  function codeRowRect(block, zeroBasedLine) {
    if (block.tagName !== 'CODE' || !state.editor) { return null; }

    var model = state.editor.getModel();
    var start = parseInt(block.getAttribute('data-src-line'), 10);
    if (!model || !isFinite(start) || start + 1 > model.getLineCount()) { return null; }

    var fenced = FENCE_OPENING.test(model.getLineContent(start + 1));
    var index = zeroBasedLine - start - (fenced ? 1 : 0);

    // Each line of code is written with its newline, the last one included.
    var text = block.textContent;
    var rows = text.split('\n').length - (text.charAt(text.length - 1) === '\n' ? 1 : 0);
    if (rows < 1 || index < 0 || index >= rows) { return null; }

    var rect = block.getBoundingClientRect();
    var height = rect.height / rows;
    return { top: rect.top + index * height, bottom: rect.top + (index + 1) * height };
  }

  // A fence's opening line, after any quote markers and list marker in front of it.
  var FENCE_OPENING = /^[\s>]*(?:(?:[-*+]|\d{1,9}[.)])\s+)?(?:`{3,}|~{3,})/;

  /*
    The bar put back on the caret's block when something other than the caret has moved it.

    A render replaces the whole preview, and the element that carried the bar goes with it. The
    caret has not moved, so nothing else would mark the new one: an edit made inside a paragraph
    - typing, a delete, an undo - lost the bar until the caret crossed into another block.
    Switching into Side by Side is the other case, because the caret was not followed while the
    preview was out of view.
  */
  function restoreActiveBlock() {
    clearActiveBlock();
    highlightActiveBlock(caretLine());
  }

  /*
    The bar taken off. Called on leaving Side by Side: the bar points the eye from the caret to
    the preview, and in Preview view there is no caret on screen to point from, so a bar left
    standing marks a paragraph for no reason the reader can see.
  */
  function clearActiveBlock() {
    activeBlock = null;
    activeLine = -1;
    placeCaretBar();
  }

  /// Set by wireSplitter below, and called when the host asks for an even split.
  var splitterReset = null;

  // --------------------------------------------------------------- splitter

  (function wireSplitter() {
    var dragging = false;

    function fractionFromClientX(clientX) {
      var bounds = els.root.getBoundingClientRect();
      if (bounds.width === 0) { return 0.5; }
      return clamp((clientX - bounds.left) / bounds.width, 0.15, 0.85);
    }

    function apply(fraction) {
      document.documentElement.style.setProperty('--mq-split', String(fraction));
      state.lineMapDirty = true;
      layoutEditors();
    }

    function resetSplit() {
      dragging = false;
      els.splitter.classList.remove('is-dragging');
      apply(0.5);
      post('splitterMoved', { position: 0.5 });
    }

    /*
      Double-click is detected from the pointer stream rather than from a dblclick handler.

      preventDefault below stops the browser starting a text selection as the splitter is
      dragged, which it must - but that same call suppresses the compatibility mouse events,
      and dblclick is one of them. A dblclick listener here would simply never run. See
      doubleClickDetector, which the source pane's grip and bar share.
    */
    var isSecondClick = doubleClickDetector();

    els.splitter.addEventListener('pointerdown', function (e) {
      // Shift or not: a double-click evens it either way, so Shift+double-click means equal halves
      // on this bar and on the source pane's alike.
      if (isSecondClick(e)) {
        resetSplit();
        e.preventDefault();
        return;
      }

      dragging = true;
      els.splitter.setPointerCapture(e.pointerId);
      els.splitter.classList.add('is-dragging');
      e.preventDefault();
    });

    els.splitter.addEventListener('pointermove', function (e) {
      if (!dragging) { return; }
      apply(fractionFromClientX(e.clientX));
    });

    function endDrag(e) {
      if (!dragging) { return; }
      dragging = false;
      els.splitter.classList.remove('is-dragging');

      if (e.pointerId !== undefined && els.splitter.hasPointerCapture(e.pointerId)) {
        els.splitter.releasePointerCapture(e.pointerId);
      }

      var fraction = parseFloat(
        getComputedStyle(document.documentElement).getPropertyValue('--mq-split')) || 0.5;

      post('splitterMoved', { position: fraction });
    }

    els.splitter.addEventListener('pointerup', endDrag);
    els.splitter.addEventListener('pointercancel', endDrag);

    // Kept as a second route in case a future input path does deliver dblclick. Harmless
    // when it never fires, and resetting an already-even split is a no-op.
    els.splitter.addEventListener('dblclick', function (e) {
      e.preventDefault();
      resetSplit();
    });

    // Published for the host, which asks for a reset when the toolbar's Split button is
    // double-clicked. The handler table is defined further down the file, so this cannot
    // register itself there directly.
    splitterReset = resetSplit;

    // Keyboard resize, so the splitter is reachable without a mouse.
    els.splitter.addEventListener('keydown', function (e) {
      var current = parseFloat(
        getComputedStyle(document.documentElement).getPropertyValue('--mq-split')) || 0.5;
      var delta = 0;

      if (e.key === 'ArrowLeft') { delta = -0.02; }
      else if (e.key === 'ArrowRight') { delta = 0.02; }
      else if (e.key === 'Home') { delta = 0.5 - current; }
      else { return; }

      e.preventDefault();
      var next = clamp(current + delta, 0.15, 0.85);
      apply(next);
      post('splitterMoved', { position: next });
    });
  }());

  // ----------------------------------------------------------- split source

  /*
    The source pane can show the document twice, one view above the other, each scrolling on its
    own: a second Monaco editor over the same model. Text, undo, markers and the decorations the
    model owns (bookmarks, spelling, link findings) are shared for free; caret, selection, scroll
    and find belong to each editor.

    state.editor is always the active half's editor, and the active half is the one the user last
    worked in. That one rule is what keeps the rest of this file correct: a command, a find, a
    caret report or a sync reads state.editor at the moment it runs and gets the half the user
    means. Nothing captures an editor when it is wired, apart from the per-editor subscriptions in
    wireEditor, which are given their own.

    Per tab and for the session only: tab.split says whether it is split, where the bar is, and
    which half is active. Nothing is written to disk.

    The preview never splits. In Split view it follows the active half, through the sync functions
    reading state.editor.
  */

  // The bar's height; app.css's --mq-source-bar says the same.
  var SPLIT_BAR_PX = 8;
  var SPLIT_DRAG_THRESHOLD_PX = 4;

  // The top padding the editors are created with; a half's one line is measured below it.
  var SOURCE_LEADING_PADDING_PX = 18;

  /*
    The band the grip sits in, above the unsplit editor; app.css's --mq-source-grip-band says the
    same. The top editor's own padding gives this much back while the band is there, so the first
    line sits exactly where it did before the band existed.
  */
  var SOURCE_GRIP_BAND_PX = 16;

  function topEditorPadding(split) {
    return {
      top: split ? SOURCE_LEADING_PADDING_PX : Math.max(2, SOURCE_LEADING_PADDING_PX - SOURCE_GRIP_BAND_PX),
      bottom: SOURCE_TRAILING_PADDING_PX
    };
  }

  /*
    Double-click from the pointer stream.

    preventDefault on pointerdown is what stops a drag handle starting a text selection, and the
    same call suppresses the compatibility mouse events, dblclick among them. So a handle that
    is dragged has to see its own second click. Shared by the vertical splitter, the grip and the
    source bar, so all three agree on what a double-click is.
  */
  function doubleClickDetector() {
    var lastAt = 0;
    var lastX = 0;
    var lastY = 0;

    return function (e) {
      var second = (e.timeStamp - lastAt) < 400
        && Math.abs(e.clientX - lastX) < 6
        && Math.abs(e.clientY - lastY) < 6;

      // A second click is not also a third click's opener.
      lastAt = second ? 0 : e.timeStamp;
      lastX = e.clientX;
      lastY = e.clientY;

      return second;
    };
  }

  function forEachEditor(fn) {
    if (state.editors.top) { fn(state.editors.top, 'top'); }
    if (state.editors.bottom) { fn(state.editors.bottom, 'bottom'); }
  }

  /*
    Every option change goes through here: both editors take it, and state.editorOptions keeps it
    for a bottom editor created later. Writing an option to state.editor alone would leave the
    other half on the old value until the next restart.
  */
  function setEditorOptions(options) {
    for (var key in options) {
      if (Object.prototype.hasOwnProperty.call(options, key)) { state.editorOptions[key] = options[key]; }
    }

    forEachEditor(function (editor) { editor.updateOptions(options); });
  }

  function layoutEditors() {
    forEachEditor(function (editor) { editor.layout(); });
  }

  /// The editor holding the keyboard, text or one of its widgets, or null.
  function editorWithFocus() {
    var found = null;

    forEachEditor(function (editor) {
      if (!found && editor.hasWidgetFocus && editor.hasWidgetFocus()) { found = editor; }
    });

    return found;
  }

  /// The editor whose text has the keyboard, or null. What a paste is about.
  function focusedEditor() {
    var found = null;

    forEachEditor(function (editor) {
      if (!found && editor.hasTextFocus()) { found = editor; }
    });

    return found;
  }

  function anyEditorHasFocus() {
    return editorWithFocus() !== null;
  }

  /// The half under a point on the page, for a right-click, a drop or a hover.
  function editorAtPoint(clientX, clientY) {
    var bottom = state.editors.bottom;

    if (bottom && isSourceSplit()) {
      var box = els.monacoHostBottom.getBoundingClientRect();
      if (clientY >= box.top && clientY <= box.bottom && clientX >= box.left && clientX <= box.right) {
        return bottom;
      }
    }

    return state.editors.top;
  }

  function halfOf(editor) {
    return editor && editor === state.editors.bottom ? 'bottom' : 'top';
  }

  /// The active tab's split record, made on first use.
  function splitOf(tab) {
    if (!tab) { return null; }

    if (!tab.split) {
      tab.split = { open: false, fraction: 0.5, activeHalf: 'top', sourceEverActive: false };
    }

    return tab.split;
  }

  function isSourceSplit() {
    var tab = state.activeTabId ? state.tabs[state.activeTabId] : null;
    return !!(tab && tab.split && tab.split.open && state.editors.bottom);
  }

  /*
    The editor a navigation lands in: the active half, or the top one while the source has never
    been worked in on this tab - a tab opened in Preview view, say, whose bottom half nobody chose.
    Makes that half active without taking the keyboard; a caller that wants the keyboard asks.
  */
  function navigationEditor() {
    var tab = state.activeTabId ? state.tabs[state.activeTabId] : null;
    var split = splitOf(tab);

    if (split && isSourceSplit() && !split.sourceEverActive) { setActiveHalf('top'); }
    if (split) { split.sourceEverActive = true; }

    return state.editor;
  }

  /*
    The current-line band, for one half: the preference's value in the active half and none in
    the other, so the band is one of the marks that says which half the next key goes to. Unsplit
    the single editor has the preference's value. A user who turned the band off never gets it
    back from here.
  */
  function lineBandFor(editor) {
    if (!isSourceSplit()) { return state.lineBand; }
    return editor === state.editor ? state.lineBand : 'none';
  }

  function applyLineBands() {
    forEachEditor(function (editor) {
      editor.updateOptions({ renderLineHighlight: lineBandFor(editor) });
    });
  }

  /*
    Makes one half the active one. Everything that reads state.editor follows from here: the
    status bar and the outline are told the caret again, a placement still settling from the other
    half's scroll is let go, and in Split view with sync on the preview is put under this half.
  */
  function setActiveHalf(half) {
    var editor = half === 'bottom' && state.editors.bottom ? state.editors.bottom : state.editors.top;
    var tab = state.activeTabId ? state.tabs[state.activeTabId] : null;
    var split = splitOf(tab);

    if (split) { split.activeHalf = halfOf(editor); }

    if (state.editor === editor) {
      paintActiveHalf();
      return;
    }

    state.editor = editor;
    state.activeHalf = halfOf(editor);

    // These described the other half's scroll.
    cancelModeSwitch();
    placedEditorScrollTop = null;
    missedSourceScroll = false;

    applyLineBands();
    paintActiveHalf();

    emitStats();
    emitCaretState();

    if (state.viewMode === 'SideBySide' && isSourceSplit()) { syncEditorToPreview(); }
  }

  /// The strip down the active half's left edge, and the separator's reading for a screen reader.
  function paintActiveHalf() {
    var split = isSourceSplit();
    var bottomActive = split && state.editor === state.editors.bottom;

    els.monacoHost.classList.toggle('is-active-half', split && !bottomActive);
    els.monacoHostBottom.classList.toggle('is-active-half', bottomActive);
  }

  /*
    The faint strip while the keyboard is somewhere else: the half it marks is still where the next
    jump lands. Asked after a blur settles, because focus moving from one half to the other blurs
    the first before the second takes it.
  */
  function noteSourceFocusLeft() {
    setTimeout(function () {
      els.sourcePane.classList.toggle('is-away', !anyEditorHasFocus());
    }, 0);
  }

  /// The one-line minimum for a half, in pixels: the top padding, a line, and a horizontal scroll bar when lines do not wrap.
  function minimumHalfHeight() {
    var editor = state.editors.top;
    var lineHeight = editor && state.monaco
      ? editor.getOption(state.monaco.editor.EditorOption.lineHeight)
      : 20;

    return SOURCE_LEADING_PADDING_PX + lineHeight + (state.wordWrap ? 0 : 12);
  }

  /// Whether the source pane is tall enough to hold two one-line halves and the bar.
  function canSplitSource() {
    var height = els.sourcePane.clientHeight;

    // A pane that is not laid out has not been asked; say yes, and let the open itself clamp.
    if (height === 0) { return state.viewMode !== 'Preview'; }

    return height >= (2 * minimumHalfHeight()) + SPLIT_BAR_PX;
  }

  /// The bar's fraction kept inside the one-line minimum at both ends.
  function clampSplitFraction(fraction) {
    var height = els.sourcePane.clientHeight;
    if (height === 0) { return clamp(fraction, 0.1, 0.9); }

    var low = (minimumHalfHeight() + (SPLIT_BAR_PX / 2)) / height;
    var high = 1 - low;

    if (low > high) { return 0.5; }

    return clamp(fraction, low, high);
  }

  /*
    The window, the zoom or a preference changed the room. An open split is never closed by it:
    the bar moves so both halves keep their line. Only the user closes a split.
  */
  function clampSourceSplit() {
    var tab = state.activeTabId ? state.tabs[state.activeTabId] : null;
    var split = splitOf(tab);

    if (split && split.open) {
      var clamped = clampSplitFraction(split.fraction);
      if (clamped !== split.fraction) { setSplitFraction(clamped); }
    }

    reportSourceSplitIfChanged();
  }

  /// The bottom editor, made the first time any tab splits and kept from then on.
  function ensureBottomEditor() {
    if (state.editors.bottom || !state.monaco) { return state.editors.bottom; }

    var options = {};
    for (var key in state.editorOptions) {
      if (Object.prototype.hasOwnProperty.call(state.editorOptions, key)) { options[key] = state.editorOptions[key]; }
    }

    options.model = null;
    options.ariaLabel = 'Markdown source, bottom half';

    // Monaco's theme is global, and naming one at create time sets it for every editor: the one
    // in force now, not the one the top editor was made with.
    options.theme = monacoThemeName();
    options.renderLineHighlight = 'none';

    var bottom = state.monaco.editor.create(els.monacoHostBottom, options);

    state.editors.bottom = bottom;
    wireEditor(bottom, 'bottom');

    return bottom;
  }

  function setSplitFraction(fraction) {
    var tab = state.activeTabId ? state.tabs[state.activeTabId] : null;
    var split = splitOf(tab);

    if (split) { split.fraction = fraction; }

    els.sourcePane.style.setProperty('--mq-source-split', String(fraction));
    els.sourceSplitter.setAttribute('aria-valuenow', String(Math.round(fraction * 100)));

    layoutSourceHalves();
  }

  /*
    Laid out inside layingOutForModeSwitch, as the vertical splitter's moves are: a re-wrap from the
    new size raises a scroll event, and the scroll handler would take it for the reader moving.
  */
  function layoutSourceHalves() {
    state.lineMapDirty = true;
    layingOutForModeSwitch = true;
    try { layoutEditors(); } finally { layingOutForModeSwitch = false; }
    updateWrapGlyphs();
  }

  /// Puts the pane's shape and marks in step with the active tab's split.
  function applySplitLayout() {
    var tab = state.activeTabId ? state.tabs[state.activeTabId] : null;
    var split = splitOf(tab);
    var open = !!(split && split.open && state.editors.bottom);

    els.sourcePane.classList.toggle('is-split', open);
    els.sourcePane.classList.remove('is-collapsing-top', 'is-collapsing-bottom');

    if (open) {
      els.sourcePane.style.setProperty('--mq-source-split', String(split.fraction));
      els.sourceSplitter.setAttribute('aria-valuenow', String(Math.round(split.fraction * 100)));
    }

    state.editors.top.updateOptions({
      ariaLabel: open ? 'Markdown source, top half' : 'Markdown source',
      padding: topEditorPadding(open)
    });

    applyLineBands();
    paintActiveHalf();
    layoutSourceHalves();
  }

  var reportedSplit = null;

  /// Tells the host whether the active tab is split and whether it could be, when either changed.
  function reportSourceSplitIfChanged() {
    var id = state.activeTabId;
    if (!id) { return; }

    var open = isSourceSplit();
    var canSplit = open || canSplitSource();
    var key = id + '|' + open + '|' + canSplit;

    if (key === reportedSplit) { return; }

    reportedSplit = key;
    post('sourceSplitChanged', { documentId: id, open: open, canSplit: canSplit });
  }

  /*
    Opens the split at a fraction: the tab's last one, unless the caller names one. The bottom half
    starts where the top one is, so nothing on screen jumps, and the top half stays active.

    Returns false, having said why, when it cannot: in Preview view, or with too little room.
  */
  function openSourceSplit(fraction) {
    var tab = state.activeTabId ? state.tabs[state.activeTabId] : null;
    var split = splitOf(tab);

    if (!split) { return false; }

    if (state.viewMode === 'Preview') {
      post('command', { name: 'sourceSplitNeedsSource' });
      return false;
    }

    if (!canSplitSource()) {
      post('command', { name: 'sourceSplitNoRoom' });
      return false;
    }

    if (split.open && state.editors.bottom) {
      if (typeof fraction === 'number') { setSplitFraction(clampSplitFraction(fraction)); }
      return true;
    }

    var bottom = ensureBottomEditor();
    if (!bottom) { return false; }

    var top = state.editors.top;
    var place = top.saveViewState();

    state.suppressEditorEvents = true;
    try {
      bottom.setModel(tab.model);
      if (place) { bottom.restoreViewState(place); }
    } finally {
      state.suppressEditorEvents = false;
    }

    split.open = true;
    split.fraction = clampSplitFraction(typeof fraction === 'number' ? fraction : split.fraction);

    applySplitLayout();
    paintSelectionForeground();

    // After the layout: the half has a size only now, and the restored scroll is put back
    // against it.
    if (place) { bottom.restoreViewState(place); }

    reportSourceSplitIfChanged();
    return true;
  }

  /*
    Closes the split, keeping one half: its caret, selection and scroll move to the single editor.
    Ctrl+\, the menu and a double-click on the bar keep the active half; a drag to the edge keeps
    the half still showing.
  */
  function closeSourceSplit(keep) {
    var tab = state.activeTabId ? state.tabs[state.activeTabId] : null;
    var split = splitOf(tab);
    var top = state.editors.top;
    var bottom = state.editors.bottom;

    if (!split || !split.open) { return; }

    var keepHalf = keep === 'bottom' || keep === 'top' ? keep : split.activeHalf;
    var hadKeyboard = anyEditorHasFocus();
    var place = keepHalf === 'bottom' && bottom && bottom.getModel() ? bottom.saveViewState() : null;

    if (place) {
      state.suppressEditorEvents = true;
      try { top.restoreViewState(place); } finally { state.suppressEditorEvents = false; }
    }

    split.open = false;
    split.activeHalf = 'top';
    state.editor = top;
    state.activeHalf = 'top';

    if (bottom) {
      state.suppressEditorEvents = true;
      try { bottom.setModel(null); } finally { state.suppressEditorEvents = false; }
    }

    applySplitLayout();
    paintSelectionForeground();

    // Again at the single editor's new height, so the kept half's scroll lands where it was.
    if (place) { top.restoreViewState(place); }

    if (hadKeyboard) { top.focus(); }

    emitStats();
    emitCaretState();
    reportSourceSplitIfChanged();
  }

  /// The keys' way in: Preview view and an empty window answer for themselves.
  function requestSourceSplit(action) {
    if (!state.activeTabId) { return; }

    if (state.viewMode === 'Preview') {
      post('command', { name: 'sourceSplitNeedsSource' });
      return;
    }

    if (action === 'even') { evenSourceSplit(); } else { toggleSourceSplit(); }
  }

  /// Ctrl+\ and View > Split Source.
  function toggleSourceSplit() {
    if (isSourceSplit()) {
      closeSourceSplit();
    } else {
      openSourceSplit();
    }
  }

  /// Ctrl+Shift+\: two equal halves, opening the split if it is closed.
  function evenSourceSplit() {
    if (isSourceSplit()) {
      setSplitFraction(clampSplitFraction(0.5));
    } else {
      openSourceSplit(0.5);
    }
  }

  /*
    F6 and Shift+F6: the keyboard to the next pane on screen, in reading order - top half, bottom
    half, preview - and around. Only a move: nothing in the preview gains a way to edit.
  */
  function cyclePanes(direction) {
    var panes = [];

    if (state.viewMode !== 'Preview') {
      panes.push('top');
      if (isSourceSplit()) { panes.push('bottom'); }
    }

    if (state.viewMode !== 'Source') { panes.push('preview'); }

    if (panes.length < 2) {
      post('command', { name: 'nothingToMoveTo' });
      return;
    }

    var editor = editorWithFocus();
    var inPreview = !editor && document.hasFocus() && document.activeElement === els.preview;
    var next;

    if (editor || inPreview) {
      var at = panes.indexOf(editor ? halfOf(editor) : 'preview');
      if (at < 0) { at = 0; }
      next = panes[(at + (direction < 0 ? panes.length - 1 : 1)) % panes.length];
    } else {
      /*
        From outside the panes - the tab strip, a panel, the bar - F6 goes back into the pane last
        in use rather than past it: the active half, or the preview when that was where the
        reader was.
      */
      var last = state.focusedPane === 'Preview' ? 'preview' : state.activeHalf;
      next = panes.indexOf(last) >= 0 ? last : panes[0];
    }

    if (next === 'preview') {
      els.preview.focus({ preventScroll: true });
      state.focusedPane = 'Preview';
      post('paneFocused', { pane: 'Preview' });
      announce('Preview');
      return;
    }

    var target = next === 'bottom' ? state.editors.bottom : state.editors.top;
    target.focus();

    /*
      The keyboard arriving where the caret cannot be seen is a keyboard with nowhere visible to
      type: a half scrolled by the wheel while it was inactive leaves its caret off screen. So the
      caret is brought into view, in the middle of the half - but only when it is off screen; a
      caret already showing stays exactly where it is, and so does the text around it.
    */
    var caret = target.getPosition();
    if (caret) { target.revealPositionInCenterIfOutsideViewport(caret); }

    announce(isSourceSplit() ? (next === 'bottom' ? 'Source, bottom half' : 'Source, top half') : 'Source');
  }

  /*
    Go to Reference (F12) and Go to Next Use (Shift+F12), from the keys, the Edit menu and the
    source pane's right-click menu. Two jobs, one key each:

    - F12 swaps between where the caret is and what it refers to. On a use - a footnote marker, a
      reference link, a #link, an abbreviation - it goes to the definition or target; pressed
      again there, it goes back to exactly where it came from, and again to the definition. On a
      definition or a heading it goes to the first use, and back the same way.
    - Shift+F12 walks the uses of what the caret is on, wrapping: from a definition or a heading
      the first use, from a use the one after it.

    Where the answer is shown:

    - In place: the caret moves there, as Find Next moves it, and the text scrolls only if the
      place is off screen, to the middle. Always so with one source pane, which is never split for
      it; with a split source too when Preferences turns "show in the other half" off.
    - In the other half, with a split source and that preference on (the default): the other half
      is taken there, and the half the user is working in, with its caret, stays where it was.
      F12 then has nothing to come back from - the caret never left - so it is always a fresh
      question; Shift+F12 steps the other half on from where its last answer put it.

    The host says which with the answer, since it holds the preference. What is navigable is a
    question about markdown, answered in C# against the same parse the preview is drawn from. The
    live text travels with the request, so the answer is about the text on screen; the version
    comes back with the answer, and one that no longer matches is dropped. The one move made
    without asking is F12's way back, which only returns the caret to where it was.
  */
  var referenceStep = null;

  function referenceRequest(nextUse) {
    var id = state.activeTabId;
    var editor = state.editor;
    var model = editor && editor.getModel();
    var position = editor && editor.getPosition();

    if (!id || !model || !position) { return; }

    if (state.viewMode === 'Preview') {
      post('command', { name: 'sourceSplitNeedsSource' });
      return;
    }

    var version = model.getVersionId();
    var split = isSourceSplit();
    var other = split ? otherHalfEditor() : null;
    var last = referenceStep;

    var same = !!(last && last.documentId === id && last.version === version
      && last.split === split && last.half === state.activeHalf && last.target);

    // F12 where the last F12 landed, in place: back to where it came from, without asking.
    if (!nextUse && same && !last.inOtherHalf && last.kind === 'reference'
      && samePosition(position, last.target)) {
      var back = last.origin;
      var range = new state.monaco.Range(back.lineNumber, back.column, back.lineNumber, back.column);

      editor.setPosition(back);
      editor.revealRangeInCenterIfOutsideViewport(range);
      flashReference(editor, range);

      last.origin = last.target;
      last.target = { lineNumber: back.lineNumber, column: back.column };
      return;
    }

    // Shift+F12 again with the caret unmoved and the other half still on its last use: the next
    // one after that, since the caret's own use has not changed.
    var after = null;

    if (nextUse && same && last.inOtherHalf && last.kind === 'nextUse' && other
      && samePosition(position, last.origin) && samePosition(other.getPosition(), last.target)) {
      after = last.target;
    }

    referenceStep = {
      documentId: id,
      version: version,
      kind: nextUse ? 'nextUse' : 'reference',
      split: split,
      half: state.activeHalf,
      origin: { lineNumber: position.lineNumber, column: position.column },
      inOtherHalf: false,
      target: null
    };

    post('goToReference', {
      documentId: id,
      version: version,
      text: model.getValue(),
      line: position.lineNumber - 1,
      column: position.column - 1,
      nextUse: !!nextUse,
      afterLine: after ? after.lineNumber - 1 : -1,
      afterColumn: after ? after.column - 1 : 0
    });
  }

  function goToReference() { referenceRequest(false); }

  function goToNextUse() { referenceRequest(true); }

  function otherHalfEditor() {
    if (!state.editors.bottom) { return null; }
    return state.editor === state.editors.bottom ? state.editors.top : state.editors.bottom;
  }

  function samePosition(a, b) {
    return !!(a && b && a.lineNumber === b.lineNumber && a.column === b.column);
  }

  /// The host's answer: the target, zero-based, in the text of the version it was asked about.
  function revealReference(p) {
    var tab = state.tabs[p.documentId];
    var step = referenceStep;

    if (!tab || p.documentId !== state.activeTabId || !step) { return; }
    if (tab.model.getVersionId() !== p.version || step.version !== p.version) { return; }

    // The pane changed shape while the host was answering; the answer was for the other shape.
    if (step.split !== isSourceSplit()) { return; }

    var inOtherHalf = step.split && !!p.inOtherHalf;
    var editor = inOtherHalf ? otherHalfEditor() : state.editor;
    if (!editor) { return; }

    var line = clamp(p.line + 1, 1, tab.model.getLineCount());
    var column = clamp(p.column + 1, 1, tab.model.getLineMaxColumn(line));
    var end = clamp(column + Math.max(0, p.length || 0), column, tab.model.getLineMaxColumn(line));
    var range = new state.monaco.Range(line, column, line, end);

    editor.setPosition({ lineNumber: line, column: column });
    editor.revealRangeInCenterIfOutsideViewport(range);

    step.inOtherHalf = inOtherHalf;
    step.target = { lineNumber: line, column: column };

    flashReference(editor, range);
  }

  /// A short highlight on where Go to Reference went, in that editor only.
  function flashReference(editor, range) {
    if (!editor.mqReferenceFlash) { editor.mqReferenceFlash = editor.createDecorationsCollection(); }

    var flash = editor.mqReferenceFlash;
    var whole = range.isEmpty();

    flash.set([{
      range: range,
      options: whole
        ? { isWholeLine: true, className: 'mq-reference-flash', description: 'marqora-reference' }
        : { inlineClassName: 'mq-reference-flash', description: 'marqora-reference' }
    }]);

    clearTimeout(editor.mqReferenceFlashTimer);
    editor.mqReferenceFlashTimer = setTimeout(function () { flash.clear(); }, 600);
  }

  /*
    A short message for a screen reader, through a live region made on first use. Nothing a sighted
    reader sees: the strip and the focus already show where the keyboard went.
  */
  var announcer = null;

  function announce(text) {
    if (!announcer) {
      announcer = document.createElement('div');
      announcer.className = 'mq-visually-hidden';
      announcer.setAttribute('role', 'status');
      announcer.setAttribute('aria-live', 'polite');
      document.body.appendChild(announcer);
    }

    announcer.textContent = '';
    setTimeout(function () { announcer.textContent = text; }, 30);
  }

  /*
    The grip and the bar.

    The grip opens: a drag down past the threshold opens the split with the bar under the pointer,
    and from there it is the bar's drag; a double-click opens two equal halves. The bottom editor
    is made on the grip's pointerdown, before the threshold, so the first drag does not stutter on
    creating it.

    The bar resizes, down to one line a half. Dragged past that toward an edge, the half beyond it
    fades, and letting go there closes the split keeping the half still showing; dragging back
    first brings it back. A double-click on the bar closes, keeping the active half.
  */
  function wireSourceSplitHandles() {
    var gripClicks = doubleClickDetector();
    var barClicks = doubleClickDetector();

    // The drag in progress: { pointerId, startY, opened, handle }.
    var drag = null;
    var collapsing = null;

    function fractionAt(clientY) {
      var box = els.sourcePane.getBoundingClientRect();
      if (box.height === 0) { return 0.5; }
      return (clientY - box.top) / box.height;
    }

    /// Which half a pointer at this fraction is collapsing, or null while both keep their line.
    function collapsingAt(fraction) {
      var height = els.sourcePane.clientHeight;
      var low = (minimumHalfHeight() + (SPLIT_BAR_PX / 2)) / height;
      var slack = (minimumHalfHeight() / 2) / height;

      if (fraction < low - slack) { return 'top'; }
      if (fraction > 1 - low + slack) { return 'bottom'; }
      return null;
    }

    function follow(clientY) {
      var fraction = fractionAt(clientY);

      showResizing(true);

      collapsing = collapsingAt(fraction);
      els.sourcePane.classList.toggle('is-collapsing-top', collapsing === 'top');
      els.sourcePane.classList.toggle('is-collapsing-bottom', collapsing === 'bottom');

      setSplitFraction(clampSplitFraction(fraction));
    }

    function begin(handle, e) {
      drag = { pointerId: e.pointerId, startY: e.clientY, opened: isSourceSplit(), handle: handle };
      collapsing = null;
      handle.setPointerCapture(e.pointerId);
      handle.classList.add('is-dragging');
      e.preventDefault();
    }

    // The pointer shape for the whole page once a drag is really moving the bar, so it does not
    // flicker to the I-beam over the text the bar passes.
    function showResizing(on) {
      document.body.classList.toggle('mq-row-resizing', on);
    }

    function finish(e) {
      if (!drag || (e.pointerId !== undefined && e.pointerId !== drag.pointerId)) { return; }

      var handle = drag.handle;
      var opened = drag.opened;

      drag = null;
      handle.classList.remove('is-dragging');
      showResizing(false);

      if (e.pointerId !== undefined && handle.hasPointerCapture(e.pointerId)) {
        handle.releasePointerCapture(e.pointerId);
      }

      els.sourcePane.classList.remove('is-collapsing-top', 'is-collapsing-bottom');

      if (!opened) { return; }

      // The half past its last line goes; the one still showing stays.
      if (collapsing === 'top') { closeSourceSplit('bottom'); }
      else if (collapsing === 'bottom') { closeSourceSplit('top'); }

      collapsing = null;
    }

    els.sourceGrip.addEventListener('pointerdown', function (e) {
      if (e.button !== 0) { return; }

      if (gripClicks(e)) {
        e.preventDefault();
        openSourceSplit(0.5);
        return;
      }

      if (state.viewMode === 'Preview' || !state.activeTabId) { return; }

      // Made now, hidden, so the drag that follows has nothing to wait for.
      ensureBottomEditor();
      begin(els.sourceGrip, e);
    });

    els.sourceGrip.addEventListener('pointermove', function (e) {
      if (!drag || drag.handle !== els.sourceGrip) { return; }

      if (!drag.opened) {
        if (e.clientY - drag.startY < SPLIT_DRAG_THRESHOLD_PX) { return; }

        drag.opened = openSourceSplit(clampSplitFraction(fractionAt(e.clientY)));
        if (!drag.opened) { finish(e); return; }
      }

      follow(e.clientY);
    });

    els.sourceGrip.addEventListener('pointerup', finish);
    els.sourceGrip.addEventListener('pointercancel', finish);

    els.sourceSplitter.addEventListener('pointerdown', function (e) {
      if (e.button !== 0) { return; }

      // A double-click closes, keeping the active half; with Shift held it evens the halves
      // instead, the mouse's way to what Ctrl+Shift+\ does. Shift on the second click decides.
      if (barClicks(e)) {
        e.preventDefault();

        if (e.shiftKey) {
          setSplitFraction(clampSplitFraction(0.5));
        } else {
          closeSourceSplit();
        }

        return;
      }

      begin(els.sourceSplitter, e);
    });

    els.sourceSplitter.addEventListener('pointermove', function (e) {
      if (!drag || drag.handle !== els.sourceSplitter) { return; }
      follow(e.clientY);
    });

    els.sourceSplitter.addEventListener('pointerup', finish);
    els.sourceSplitter.addEventListener('pointercancel', finish);

    // Up and Down move the bar, Home evens it; never past a half's last line.
    els.sourceSplitter.addEventListener('keydown', function (e) {
      var tab = state.activeTabId ? state.tabs[state.activeTabId] : null;
      var split = splitOf(tab);
      if (!split || !split.open) { return; }

      var next;

      if (e.key === 'ArrowUp') { next = split.fraction - 0.02; }
      else if (e.key === 'ArrowDown') { next = split.fraction + 0.02; }
      else if (e.key === 'Home') { next = 0.5; }
      else { return; }

      e.preventDefault();
      setSplitFraction(clampSplitFraction(next));
    });
  }

  // ------------------------------------------------------------ wrap glyphs

  /*
    Monaco has no option for marking where a wrapped line continues, so the markers are
    drawn as an overlay.

    Everything needed is public API: getTopForLineNumber gives the pixel top of a model
    line, and the gap to the following line divided by the line height is the number of
    visual rows that line occupies. A marker is placed at the right edge of every row but
    the last. Only the visible range is measured, so the cost does not grow with the file.
  */

  // One layer per editor, inside that editor's own host, so each half marks its own lines.
  var wrapLayers = { top: null, bottom: null };

  function ensureWrapLayer(half) {
    if (!wrapLayers[half]) {
      var layer = document.createElement('div');
      layer.className = 'mq-wrap-layer';
      layer.setAttribute('aria-hidden', 'true');
      (half === 'bottom' ? els.monacoHostBottom : els.monacoHost).appendChild(layer);
      wrapLayers[half] = layer;
    }

    return wrapLayers[half];
  }

  function updateWrapGlyphs() {
    if (!state.monaco) { return; }
    forEachEditor(updateWrapGlyphsFor);
  }

  function updateWrapGlyphsFor(editor, half) {
    var layer = ensureWrapLayer(half);
    var model = editor.getModel();

    if (!state.showWrapGlyph || !state.wordWrap || !model) {
      if (layer.firstChild) { layer.textContent = ''; }
      return;
    }

    var lineHeight = editor.getOption(state.monaco.editor.EditorOption.lineHeight);
    var layout = editor.getLayoutInfo();
    var scrollTop = editor.getScrollTop();
    var lineCount = model.getLineCount();
    var ranges = editor.getVisibleRanges();
    var markers = [];

    for (var r = 0; r < ranges.length; r++) {
      var from = ranges[r].startLineNumber;
      var to = ranges[r].endLineNumber;

      for (var line = from; line <= to; line++) {
        var top = editor.getTopForLineNumber(line);
        var bottom = line < lineCount ? editor.getTopForLineNumber(line + 1) : top + lineHeight;
        var rows = Math.round((bottom - top) / lineHeight);

        // A single-row line has nothing to mark.
        for (var row = 0; row < rows - 1; row++) {
          markers.push(Math.round(top - scrollTop + (row * lineHeight)));
        }
      }
    }

    paintWrapMarkers(layer, markers, lineHeight, layout);
  }

  function paintWrapMarkers(layer, tops, lineHeight, layout) {
    // Reuse the existing nodes: this runs on every scroll frame.
    while (layer.childElementCount > tops.length) {
      layer.removeChild(layer.lastChild);
    }

    while (layer.childElementCount < tops.length) {
      var glyph = document.createElement('span');
      glyph.className = 'mq-wrap-glyph';
      layer.appendChild(glyph);
    }

    var right = Math.max(0, layout.width - layout.contentLeft - layout.verticalScrollbarWidth);

    for (var i = 0; i < tops.length; i++) {
      var node = layer.children[i];
      node.style.top = tops[i] + 'px';
      node.style.left = (layout.contentLeft + right - 14) + 'px';
      node.style.height = lineHeight + 'px';
      node.style.lineHeight = lineHeight + 'px';
    }
  }

  // ----------------------------------------------------------------- monaco

  function defineThemes(monaco) {
    var style = getComputedStyle(document.documentElement);

    function token(name) { return style.getPropertyValue(name).trim(); }

    /*
      The same color, quieter: an alpha byte on the end of a plain #rrggbb.

      A color that already carries alpha, or is not hex at all, is handed back untouched -
      Monaco reads these with Color.fromHex and paints anything malformed bright red, and a
      derived color is not worth that. Derived rather than sent as a third value, so the
      host's MatchColors stays the one place a color is chosen.
    */
    function soften(hex, alpha) {
      return /^#[0-9a-fA-F]{6}$/.test(hex) ? hex + alpha : hex;
    }

    /*
      The accent, which Monaco is given for the active line number and nothing else.

      Read once, with a fallback, because app.css no longer names it: setTheme puts it on the
      document from the host's AccentColors, the way it already does the match colors, and
      this can run before the first setTheme arrives. An empty value would not simply be
      ignored - Monaco reads these with Color.fromHex and paints anything it cannot
      understand bright red - so until the accent lands the active line keeps the color of
      the inactive ones. setTheme calls this again, and the teal arrives with it.
    */
    var accent = token('--mq-accent') || token('--mq-text-tertiary');

    /*
      The find/replace bar, the same in both themes because every value is a token app.css
      re-points for dark.

      Monaco's own answer was #f3f3f3 on our white page and #252526 on our #1f1f1f - a
      panel within a few percent of what it floats over, with no border, so the bar was lost
      in light mode and not much better in dark. It now sits on the inset gray with the
      strong border round it, and its input takes the page color back, so the field reads as
      a field inside the panel rather than more panel. The shadow is not here: Monaco draws it
      from a variable the standalone editor never defines, so app.css gives it one.

      The Aa / ab / .* toggles take Marqora's teal when on, the color the app's other find
      marks already wear, rather than Monaco's blue - and a fill as well as the outline, so on
      and off can be told apart at a glance. soften leaves the fallback gray alone until the
      accent arrives, as it does everything that is not plain hex.
    */
    function findWidgetColors(target) {
      target['editorWidget.background'] = token('--mq-bg-inset');
      target['editorWidget.border'] = token('--mq-border-strong');
      target['widget.border'] = token('--mq-border-strong');
      target['input.background'] = token('--mq-bg');
      target['input.border'] = token('--mq-border-strong');
      target['inputOption.activeBorder'] = accent;
      target['inputOption.activeBackground'] = soften(accent, '33');
      target['inputOption.activeForeground'] = token('--mq-text');
      return target;
    }

    monaco.editor.defineTheme('marqora-light', {
      base: 'vs',
      inherit: true,
      rules: [],
      colors: findWidgetColors({
        'editor.background': token('--mq-bg'),
        'editor.foreground': token('--mq-text'),
        'editorLineNumber.foreground': token('--mq-text-tertiary'),
        'editorLineNumber.activeForeground': accent,
        'editorGutter.background': token('--mq-bg'),
        'editor.lineHighlightBackground': token('--mq-bg-subtle'),
        'editorIndentGuide.background1': token('--mq-border'),
        // Monaco's default whitespace marks are nearly invisible; a tinted color makes
        // Show Whitespace actually readable without competing with the text.
        'editorWhitespace.foreground': token('--mq-whitespace'),

        /*
          The spelling tick, and the one place it is chosen.

          Misspellings are drawn as decorations rather than markers, so this key no longer
          colors a squiggle - the stylesheet does that. What it still colors is the tick each
          one puts in the overview ruler, which names this id rather than a hex value so the
          ticks follow a theme change without anything being re-checked. See setSpelling.

          Nothing else in the app publishes an Info marker, so the key is free for this.

          --mq-tick-spelling rather than the --mq-danger the squiggle uses, which is the part
          that changed. The two are the same claim at two sizes, and a color that reads as red
          under a word does not necessarily read as red on a two-pixel tick with nothing beside
          it. app.css sets out the measurements; the short version is that the squiggle reds and
          ambers were the same darkness, so their ticks were two dark smudges.
        */
        'editorInfo.foreground': token('--mq-tick-spelling'),

        /*
          The tick for a missing image, a broken link or a dead anchor - one color for the three,
          because they make one claim: the document promises something that is not there.

          Monaco has a default for this and it is not the app's amber and does not follow a theme
          change, so it is named here rather than left to be inherited. --mq-tick-link rather
          than the squiggle's --mq-warning, for the reason the line above gives.
        */
        'editorWarning.foreground': token('--mq-tick-link'),

        /*
          The missing-alt-text tick. Quieter than either on purpose: this one reports a
          description nobody has written yet, not a link that leads nowhere, and the ruler should
          say which is which at a glance.

          The one tick that still takes the squiggle's own token. Gray beside three hues is
          unmistakable at any size, so there was nothing to tune and a second token would only
          be somewhere else for the same value to drift from.
        */
        'editorHint.foreground': token('--mq-text-tertiary'),

        /*
          The blocked-picture tick, borrowing --mq-blocked the way the three lines above borrow
          theirs. app.css draws the dotted underline from the same token, which is what keeps the
          ruler and the mark the same color.

          Named editorError.foreground only because it is a free, registered color slot: the app
          publishes nothing at Error severity - StyleChecks is the only source of markers and it
          reports Hint - so Monaco will never draw anything else with it. Exactly the argument
          editorInfo.foreground makes above for carrying the misspelling ticks. It is not a claim
          that these are errors; they are the one mark in the pane that reports no fault at all.
        */
        'editorError.foreground': token('--mq-blocked'),

        /*
          The bookmark tick, on a free registered slot for the same
          reason the error slot above carries the blocked pictures: the merge-conflict ruler is
          never drawn in this editor. See BOOKMARK_TICK_COLOR. The accent, like the bookmark in
          the gutter, and full width, so it reads over a spelling tick on the same line.
        */
        [BOOKMARK_TICK_COLOR]: accent,

        /*
          One color for both, so a selection does not change color when the keyboard
          leaves the editor.

          vs gives these two different answers - #ADD6FF focused, #E5EBF1 unfocused - and
          the second is near enough to the page to read as nothing there at all. So text
          that is still selected turns pale the moment focus goes anywhere else: the tab
          strip, a toolbar button, or the Find All window, which is exactly where stepping
          a results list leaves it. That last one is the same complaint the dark pair below
          answers with inactiveSelectionBackground; light was simply never given it.

          The value is vs's own focused color, so nothing looks different from before -
          the selection just stops dimming. Only the pair Monaco dims is set here; the find
          match colors have no unfocused form and keep vs's.
        */
        'editor.selectionBackground': token('--mq-selection-light'),
        'editor.inactiveSelectionBackground': token('--mq-selection-light')
      })
    });

    var dark = {
      'editor.background': token('--mq-bg'),
      'editor.foreground': token('--mq-text'),
      'editorLineNumber.foreground': token('--mq-text-tertiary'),
      'editorLineNumber.activeForeground': accent,
      'editorGutter.background': token('--mq-bg'),
      'editor.lineHighlightBackground': token('--mq-bg-subtle'),
      'editorIndentGuide.background1': token('--mq-border'),
      // Monaco's default whitespace marks are nearly invisible; a tinted color makes
      // Show Whitespace actually readable without competing with the text.
      'editorWhitespace.foreground': token('--mq-whitespace'),

      // The spelling tick. See the light theme above for why info means misspelling, and why
      // the ruler has a red of its own rather than borrowing the squiggle's.
      'editorInfo.foreground': token('--mq-tick-spelling'),

      // Missing images, broken links and dead anchors - one claim, one tick. See above.
      'editorWarning.foreground': token('--mq-tick-link'),

      // The missing-alt-text tick, quieter than either. See the light theme above.
      'editorHint.foreground': token('--mq-text-tertiary'),

      // The blocked-picture tick. See the light theme above for why the error slot carries it.
      'editorError.foreground': token('--mq-blocked'),

      // The bookmark tick. See the light theme above.
      [BOOKMARK_TICK_COLOR]: accent
    };

    /*
      The dark-mode hit colors: one pair, every place a match is pointed at.

      --mq-selection and --mq-selection-text are put on the document by setTheme, from the
      host's MatchColors - the single place either color is chosen, because the Find All
      window paints the same pair in WinUI. The keys below are all that one pair, because
      they are all the same idea: this is the text you asked for.

        selectionBackground          selected text, and a result picked in Find All
        inactiveSelectionBackground  the same, with the keyboard still in the Find All
                                     window - which is where stepping a results list leaves
                                     it, so without this the highlight arrives already dim
        findMatchBackground          the current match in the source pane's own Find (Ctrl+F)
        findMatchHighlightBackground the other matches Find turned up, softened, so the one
                                     being looked at still stands out from the rest

      Monaco's own vs-dark colors for these are a navy, a gray and an orange: three
      different answers to one question, and the two that matter most are the faintest.

      The foreground goes on the two that are drawn at full strength. The softened one is
      mostly page showing through, so the ordinary text color is the readable one there.

      Left out when nothing has been posted yet. defineThemes runs at editor creation as
      well, which can be before the first setTheme - and Monaco parses these with
      Color.fromHex, which paints anything it cannot understand bright red. setTheme calls
      this again after it sets them, so the definition is right by the time it counts.
    */
    var selection = token('--mq-selection');
    var selectionText = token('--mq-selection-text');

    if (selection) {
      dark['editor.selectionBackground'] = selection;
      dark['editor.inactiveSelectionBackground'] = selection;
      dark['editor.findMatchBackground'] = selection;
      dark['editor.findMatchHighlightBackground'] = soften(selection, '55');
    }

    if (selectionText) {
      dark['editor.selectionForeground'] = selectionText;
      dark['editor.findMatchForeground'] = selectionText;
    }

    monaco.editor.defineTheme('marqora-dark', {
      base: 'vs-dark',
      inherit: true,
      rules: [],
      colors: findWidgetColors(dark)
    });
  }

  function monacoThemeName() {
    return state.theme === 'Dark' ? 'marqora-dark' : 'marqora-light';
  }

  /*
    The text inside a selection, dark mode only.

    Monaco has a theme color for exactly this - editor.selectionForeground, set from
    MatchColors alongside the background - and outside a high-contrast theme it does nothing
    at all. The span it colors, .inline-selected-text, is only ever emitted when the theme
    type is high contrast; every other theme leaves selected text in its ordinary token
    color, which on an opaque selection is near-white on pale blue. Nor is there anything
    for a stylesheet to reach instead: the selection is painted as a layer behind the text
    rather than as a box around it.

    So the foreground is applied the way Monaco colors text everywhere else - an inline
    decoration over each selected range, carrying the class app.css paints from
    --mq-selection-text. The decorations belong to the editor rather than to the model: with the
    source split, each half has its own selection, and a model decoration would show one half's
    selection inked in the other. Monaco drops an editor's decorations when its model changes,
    so a tab switch paints them again from the selection it restored.

    The theme color is still set: it costs nothing, it is the documented way to say this,
    and it is what a high-contrast Windows theme would read. This is the part that shows.
  */
  function paintSelectionForeground() {
    forEachEditor(paintSelectionForegroundIn);
  }

  function paintSelectionForegroundIn(editor) {
    var tab = state.activeTabId ? state.tabs[state.activeTabId] : null;

    if (!editor.mqSelectionInk) { editor.mqSelectionInk = editor.createDecorationsCollection(); }

    if (!tab || !tab.model || editor.getModel() !== tab.model) {
      editor.mqSelectionInk.clear();
      return;
    }

    var ink = [];

    if (state.theme === 'Dark') {
      var selections = editor.getSelections() || [];

      for (var i = 0; i < selections.length; i++) {
        if (!selections[i].isEmpty()) {
          ink.push({
            range: selections[i],
            options: { inlineClassName: 'mq-selected-text', description: 'marqora-selection' }
          });
        }
      }
    }

    editor.mqSelectionInk.set(ink);
  }

  var emitTextChange = debounce(function () {
    if (!state.editor || !state.activeTabId) { return; }
    post('editorTextChanged', { documentId: state.activeTabId, text: state.editor.getValue() });
  }, 160);

  var emitStats = debounce(function () {
    if (!state.editor) { return; }

    var model = state.editor.getModel();
    if (!model) { return; }

    var position = state.editor.getPosition();
    var text = model.getValue();
    var words = text.match(/[^\s]+/g);

    post('stats', {
      // Which half the line and column are from, while the source is split; absent otherwise.
      half: isSourceSplit() ? state.activeHalf : undefined,
      line: position ? position.lineNumber : 1,
      column: position ? position.column : 1,
      lineCount: model.getLineCount(),
      words: words ? words.length : 0,
      characters: text.length
    });
  }, 220);

  /*
    Formatting-toolbar state, on its own debounce rather than riding emitStats.

    emitStats is trailing-edge at 220ms and walks the whole document for its word count, so
    toggles hung off it would sit frozen while the user typed or held an arrow key and only
    settle once they stopped. This reads one small window of lines instead, so it can run
    far more often for far less.
  */
  var CARET_STATE_MAX_LINES = 500;

  /*
    Whether undo or redo has anything to act on.

    Monaco tracks both, but keeps canUndo/canRedo off the published ITextModel surface -
    they exist to drive its own context keys - so this asks the model and shrugs if some
    future build stops answering. The shrug is `true` rather than `false`: a button that
    stays lit does exactly what it did before this was wired up, while one stuck gray
    would take the command away altogether.
  */
  function canHistory(model, method) {
    return typeof model[method] === 'function' ? !!model[method]() : true;
  }

  var emitCaretState = debounce(function () {
    var editor = state.editor;
    var model = editor && editor.getModel();
    var selection = editor && editor.getSelection();

    if (!model || !selection || !state.activeTabId) { return; }

    var first = Math.max(1, selection.startLineNumber - 1);
    var last = Math.min(model.getLineCount(), selection.endLineNumber + 1);

    /*
      Ctrl+A on a large document would otherwise ship the whole thing across the bridge on
      every selection change. Nobody is reading a checkmark for a ten-thousand-line
      selection, so the host is told to report nothing rather than sent the document.
    */
    if (last - first + 1 > CARET_STATE_MAX_LINES) {
      post('caretState', {
        documentId: state.activeTabId,
        truncated: true,
        canUndo: canHistory(model, 'canUndo'),
        canRedo: canHistory(model, 'canRedo')
      });
      return;
    }

    var lines = [];
    for (var i = first; i <= last; i++) { lines.push(model.getLineContent(i)); }

    post('caretState', {
      documentId: state.activeTabId,
      truncated: false,
      canUndo: canHistory(model, 'canUndo'),
      canRedo: canHistory(model, 'canRedo'),
      firstLine: first - 1,
      lines: lines,
      startLine: selection.startLineNumber - 1,
      startColumn: selection.startColumn - 1,
      endLine: selection.endLineNumber - 1,
      endColumn: selection.endColumn - 1
    });
  }, 60);

  function debounce(fn, wait) {
    var handle = 0;
    return function () {
      if (handle) { clearTimeout(handle); }
      handle = setTimeout(function () { handle = 0; fn(); }, wait);
    };
  }

  // -------------------------------------------------------------- shortcuts

  /*
    Which pane a zoom key means.

    In the two single-pane views there is only one answer. In split view the question is
    only ever asked from one of the two halves of a shortcut - Monaco's, which runs when the
    editor has the keyboard, or the window's, which stands down when it does - so the
    editor's own focus is the whole of it.
  */
  function focusedPane() {
    if (state.viewMode === 'Source') { return 'Source'; }
    if (state.viewMode === 'Preview') { return 'Preview'; }

    return anyEditorHasFocus() ? 'Source' : 'Preview';
  }

  function zoomActivePane(direction) {
    return function () { changeZoom(focusedPane(), direction); };
  }

  function zoomBothPanes(direction) {
    return function () { changeZoomBoth(direction); };
  }

  /*
    Every shortcut the host owns, written down once.

    Each of these has to be answered from two places. Monaco claims the keyboard whenever
    the caret is in the source pane, and a XAML accelerator never fires while the WebView
    holds it, so a key known only to the window is dead in the editor and a key known only
    to Monaco is dead everywhere else. Preview view has no editor focused at all: the source
    pane is display:none, which blurs Monaco and drops focus onto the page - which is why
    Ctrl+S did nothing while you were reading.

    So each entry is registered twice from the one declaration: with Monaco, which also puts
    it ahead of any built-in binding on the same key, and on the window for the rest of the
    page. The window half is bubble phase and stands down while the editor has focus, so
    exactly one of the two ever runs.

    `code` is a KeyboardEvent.code, and monaco.KeyCode spells its members the same way, so
    the Monaco keybinding is derived from it rather than written out a second time.

    `run` is either a command name for the host - see OnHostCommand in MainViewModel - or a
    function, for the few the shell answers by itself.

    RegisterAccelerators in MainWindow is the other half of this, for when the chrome rather
    than the WebView holds the keyboard; the two lists say the same thing and change
    together. KeyboardShortcuts.cs is what Help shows.

    Not here: Ctrl+F and its family, which need the source pane brought back before a widget
    can open (see runFindCommand below), and Ctrl+C/X/V/Z/Y/A, which are Monaco's own.
  */
  var HOST_SHORTCUTS = [
    // Files.
    { ctrl: true, code: 'KeyN', run: 'newTab' },
    { ctrl: true, code: 'KeyT', run: 'newTab' },
    { ctrl: true, code: 'KeyO', run: 'open' },
    { ctrl: true, shift: true, code: 'KeyO', run: 'openFolder' },
    { ctrl: true, code: 'KeyS', run: 'save' },
    { ctrl: true, shift: true, code: 'KeyS', run: 'saveAll' },
    { ctrl: true, alt: true, code: 'KeyS', run: 'saveAs' },
    { ctrl: true, code: 'KeyW', run: 'close' },
    { ctrl: true, code: 'F4', run: 'close' },
    { ctrl: true, shift: true, code: 'KeyW', run: 'closeAll' },
    { ctrl: true, shift: true, code: 'KeyT', run: 'reopenLastClosedTab' },
    { ctrl: true, code: 'KeyP', run: 'print' },

    /*
      Tabs. Ctrl+1 to Ctrl+8 select that tab and Ctrl+9 jumps to the last, as in every
      browser and as Help has always said.

      Ctrl+1 to Ctrl+3 used to be registered here as the view switches, so with the caret in
      the editor - which is nearly always - they selected a view, and everywhere else they
      selected a tab. The view modes are on Alt+1 to Alt+3 below, where the window has had
      them all along.
    */
    { ctrl: true, code: 'Digit1', run: 'tab.1' },
    { ctrl: true, code: 'Digit2', run: 'tab.2' },
    { ctrl: true, code: 'Digit3', run: 'tab.3' },
    { ctrl: true, code: 'Digit4', run: 'tab.4' },
    { ctrl: true, code: 'Digit5', run: 'tab.5' },
    { ctrl: true, code: 'Digit6', run: 'tab.6' },
    { ctrl: true, code: 'Digit7', run: 'tab.7' },
    { ctrl: true, code: 'Digit8', run: 'tab.8' },
    { ctrl: true, code: 'Digit9', run: 'tab.last' },
    { ctrl: true, code: 'Tab', run: 'nextTab' },
    { ctrl: true, shift: true, code: 'Tab', run: 'previousTab' },

    // View.
    { alt: true, code: 'Digit1', run: 'viewSource' },
    { alt: true, code: 'Digit2', run: 'viewSplit' },
    { alt: true, code: 'Digit3', run: 'viewPreview' },

    /*
      Alt+4 joins the three above because the outline is the other thing the View menu
      shows, though it is a toggle rather than a fourth member of that radio set. Showing
      the panel takes the keyboard into it; Escape there brings it back to the document.

      Alt+Shift+4 is the way into a panel that is already open, and back out again. It has
      to be a key of its own: from here - the caret in the source pane, the panel already
      showing - a visibility toggle could only close the thing being reached for.
    */
    { alt: true, code: 'Digit4', run: 'toggleOutline' },
    { alt: true, shift: true, code: 'Digit4', run: 'focusOutline' },

    /*
      Alt+6 and Alt+Shift+6 are the folder panel's pair, split the same way: one docks it or
      moves it to the window edge, the other goes to it and back. Alt+5 below was already taken, so the folder
      panel has the next digit.
    */
    { alt: true, code: 'Digit6', run: 'toggleFolderPanel' },
    { alt: true, shift: true, code: 'Digit6', run: 'focusFolderPanel' },

    /*
      Alt+5 turns this document's heading numbers on and off - the reading convenience for
      someone else's document that numbers its own headings, and the only View toggle that is
      about the document in front rather than a preference. The host answers it, because the
      numbers are written into the HTML by the renderer and only the host can ask for another
      one.

      Alt+Shift+1 to Alt+Shift+3 say where that document's count starts instead of only
      whether it counts. A document whose author numbered from "##" against a preference that
      starts at "#" disagrees on every heading, and moving the start is the answer to that
      rather than switching the numbers off. Three, because the preference offers three.

      Alt+Shift+4 belongs to the outline just above and is not a fourth level - the digits in
      this pair of runs mean two different things, and that is the seam between them.
    */
    { alt: true, code: 'Digit5', run: 'toggleHeadingNumbers' },
    { alt: true, shift: true, code: 'Digit1', run: 'headingNumbers.FromHeading1' },
    { alt: true, shift: true, code: 'Digit2', run: 'headingNumbers.FromHeading2' },
    { alt: true, shift: true, code: 'Digit3', run: 'headingNumbers.FromHeading3' },

    { alt: true, code: 'KeyZ', run: 'wordWrap' },

    // Spell check. The window has the same binding; this is the half that fires while the
    // caret is in the editor, which is most of the time.
    { code: 'F7', run: 'toggleSpellCheck' },

    // The corrections for the word at the caret. Answered here rather than by the host: only
    // this side knows where the caret is or what is underlined beneath it.
    { ctrl: true, code: 'Period', run: openFixMenuAtCaret },

    // Insert > Reference to Heading. Answered here for the same reason as Ctrl+. above: the
    // picker opens at the caret, and only this side knows where that is.
    { ctrl: true, code: 'KeyR', run: requestReferenceAtCaret },

    /*
      Bookmarks. Toggling and moving are answered here,
      because only this side knows where the caret and the bookmarks are; moving between files
      starts here too, and goes to the host only past the last bookmark in this document.

      These take the keys from Monaco's Rename Symbol (F2), Change All Occurrences (Ctrl+F2) and
      Linked Editing (Ctrl+Shift+F2), none of which does anything useful in markdown.
    */
    { ctrl: true, code: 'F2', run: toggleBookmarkAtCaret },
    { code: 'F2', run: gotoBookmarkKey(1, false) },
    { shift: true, code: 'F2', run: gotoBookmarkKey(-1, false) },
    { alt: true, code: 'F2', run: gotoBookmarkKey(1, true) },
    { shift: true, alt: true, code: 'F2', run: gotoBookmarkKey(-1, true) },
    { ctrl: true, shift: true, code: 'F2', run: 'bookmarks.clearDocument' },
    { alt: true, code: 'Digit7', run: 'bookmarks.window' },

    /*
      Split source. Ctrl+\ opens and closes it, Ctrl+Shift+\ evens it, F6 and Shift+F6 move the
      keyboard between the panes on screen, and F12 goes to what the caret is on (in the other half when split).
      All of it is decided on this side, which knows the view, the room and the halves.

      The backslash is matched by the key that types it (keyCode 220, Windows' VK_OEM_5) rather
      than by its place on the keyboard, as the window's own accelerator is: on a UK keyboard the
      backslash is the key beside the left Shift, a different place from a US one. Where typing a
      backslash takes AltGr, the menu item and the grip are the way in.

      F12 takes Monaco's Go to Definition, which has no provider in markdown and does nothing.
    */
    { ctrl: true, code: 'Backslash', keyCode: 220, run: function () { requestSourceSplit('toggle'); } },
    { ctrl: true, shift: true, code: 'Backslash', keyCode: 220, run: function () { requestSourceSplit('even'); } },
    { code: 'F6', run: function () { cyclePanes(1); } },
    { shift: true, code: 'F6', run: function () { cyclePanes(-1); } },
    { code: 'F12', run: function () { goToReference(); } },
    { shift: true, code: 'F12', run: function () { goToNextUse(); } },

    /*
      Zoom, answered here rather than by the host: the panes are this file's to scale, and
      the host is told afterwards so the size is remembered. Both the main row and the
      numeric keypad, and Ctrl+Shift for the two panes together, matching Ctrl+Shift+wheel.
    */
    { ctrl: true, code: 'Equal', run: zoomActivePane(1) },
    { ctrl: true, code: 'NumpadAdd', run: zoomActivePane(1) },
    { ctrl: true, code: 'Minus', run: zoomActivePane(-1) },
    { ctrl: true, code: 'NumpadSubtract', run: zoomActivePane(-1) },
    { ctrl: true, code: 'Digit0', run: zoomActivePane(0) },
    { ctrl: true, code: 'Numpad0', run: zoomActivePane(0) },
    { ctrl: true, shift: true, code: 'Equal', run: zoomBothPanes(1) },
    { ctrl: true, shift: true, code: 'NumpadAdd', run: zoomBothPanes(1) },
    { ctrl: true, shift: true, code: 'Minus', run: zoomBothPanes(-1) },
    { ctrl: true, shift: true, code: 'NumpadSubtract', run: zoomBothPanes(-1) },
    { ctrl: true, shift: true, code: 'Digit0', run: zoomBothPanes(0) },
    { ctrl: true, shift: true, code: 'Numpad0', run: zoomBothPanes(0) },

    // Edit and tools.
    { shift: true, alt: true, code: 'KeyF', run: 'formatDocument' },
    { ctrl: true, shift: true, code: 'KeyF', run: 'findAll' },
    { ctrl: true, shift: true, code: 'KeyH', run: 'replaceAll' },
    { ctrl: true, shift: true, code: 'KeyC', run: 'copyRichText' },
    { ctrl: true, code: 'F1', run: 'cheatsheet' },

    // Review. Adding a comment is answered here, because the selection it reads is on this
    // page; starting and ending a review is the host's.
    { ctrl: true, shift: true, code: 'KeyR', run: 'review.toggle' },
    { ctrl: true, shift: true, code: 'KeyM', run: requestComment },

    /*
      The Format menu.

      Headings 1 to 6 are menu-only. Ctrl+digit belongs to tab selection, and Ctrl+Alt+digit
      is indistinguishable from AltGr+digit on European layouts, where it types characters.
    */
    { ctrl: true, code: 'KeyB', run: 'md.bold' },
    { ctrl: true, code: 'KeyI', run: 'md.italic' },
    { ctrl: true, code: 'KeyK', run: 'md.link' },
    { ctrl: true, code: 'Backquote', run: 'md.inlineCode' },
    { ctrl: true, shift: true, code: 'KeyX', run: 'md.strikethrough' },
    { ctrl: true, shift: true, code: 'KeyJ', run: 'md.color.text:last' },
    { ctrl: true, shift: true, code: 'KeyG', run: 'md.color.fill:last' },
    { ctrl: true, shift: true, code: 'KeyE', run: 'formatPainter.copy' },
    { ctrl: true, shift: true, code: 'KeyP', run: 'formatPainter.paste' },
    { ctrl: true, shift: true, code: 'KeyK', run: 'md.codeBlock' },
    { ctrl: true, shift: true, code: 'Period', run: 'md.blockquote' },
    { ctrl: true, shift: true, code: 'Digit8', run: 'md.bulletList' },
    { ctrl: true, shift: true, code: 'Digit7', run: 'md.numberedList' },
    { ctrl: true, shift: true, code: 'Digit9', run: 'renumberList' },
    { ctrl: true, shift: true, code: 'BracketRight', run: 'md.headingIncrease' },
    { ctrl: true, shift: true, code: 'BracketLeft', run: 'md.headingDecrease' },

    // List depth. Tab and Shift+Tab do this too, bound separately further down because they
    // have to hand the key back to the editor when the caret is not on a list item.
    { ctrl: true, code: 'BracketRight', run: 'md.increaseIndent' },
    { ctrl: true, code: 'BracketLeft', run: 'md.decreaseIndent' },

    // Opening the menus. Format takes O because File has F, the way Windows menus have
    // always split those two. Alt on its own is watched separately, further down.
    { alt: true, code: 'KeyF', run: 'menu.file' },
    { alt: true, code: 'KeyE', run: 'menu.edit' },
    { alt: true, code: 'KeyO', run: 'menu.format' },
    { alt: true, code: 'KeyI', run: 'menu.insert' },
    { alt: true, code: 'KeyV', run: 'menu.view' },
    { alt: true, code: 'KeyT', run: 'menu.tools' },
    { alt: true, code: 'KeyR', run: 'menu.review' },
    { alt: true, code: 'KeyH', run: 'menu.help' }
  ];

  function runShortcut(entry) {
    if (typeof entry.run === 'function') { entry.run(); } else { post('command', { name: entry.run }); }
  }

  /// Binds the table to both keyboards. Called once, as the editor is created.
  // The whole of a markdown image on one line, with the alt text and the target apart.
  var IMAGE_REFERENCE = /!\[([^\]]*)\]\(\s*([^()\s]+?)(?:\s+"[^"]*")?\s*\)/g;

  /*
    A thumbnail when the pointer rests on an image reference in the source.

    This is the payoff for keeping the source pane visible. Every other editor in the category
    either hides the markdown or shows you a path; hovering the path and getting the picture is
    something only a source-first editor can offer, and it costs one provider.

    Monaco renders hover markdown through the same pipeline VS Code uses, so plain image syntax
    is enough and supportHtml is never needed. Sizing is left entirely to app.css rather than to
    the "|width=" suffix that pipeline also honours: that suffix works by putting a width
    attribute on the element, which pins one axis and leaves the stylesheet's cap on the other
    axis cropping the aspect ratio - a portrait screenshot came out squashed. Capping both axes
    in CSS with the dimensions left auto scales proportionally instead, and shows a small image
    at its own size rather than stretching it up to fill a number.

    Some cap is still required, wherever it lives: editor.main.css has no img rules at all, so an
    unsized 4K screenshot would open a hover several screens wide.

    Registered once, here, rather than per tab. Registering per document would stack providers
    and show the same thumbnail as many times as the file had been opened.
  */
  function registerImageHover(monaco) {
    monaco.languages.registerHoverProvider('markdown', {
      provideHover: function (model, position) {
        // What the checks found here, if anything. Taken first because it is the thing the
        // reader needs and the thumbnail is the thing they can already see: a squiggle whose
        // explanation is hidden below a picture explains nothing.
        var finding = linkFindingAtPosition(model, position);
        var notes = finding && finding.message ? [{ value: finding.message }] : [];

        /*
          The check has already been to the disk and found nothing there. Asking the page to
          load it anyway just puts a broken-image glyph under a sentence that has explained the
          problem - two ways of saying the same thing, one of them ugly. The thumbnail is only
          ever offered when there is reason to believe there is a picture to show.

          The two blocked kinds are refused here as well, and for a stronger reason than
          tidiness. A remote address cannot be previewed without fetching it, which is the one
          thing this app does not do - and a hover that tried would be exactly the network call
          the mark exists to say never happens. One somewhere else on the disk is refused too:
          the virtual host serves the document's own folder and nothing outside it, so the
          request could only ever come back empty.
        */
        var unshowable = finding && (finding.kind === 'MissingImage'
          || finding.kind === 'RemoteMedia'
          || finding.kind === 'OutsideFolder');

        if (!state.documentBaseUrl || unshowable) {
          return notes.length
            ? { range: finding.range, contents: notes }
            : null;
        }

        var line = model.getLineContent(position.lineNumber);
        var column = position.column - 1;

        IMAGE_REFERENCE.lastIndex = 0;

        for (var match = IMAGE_REFERENCE.exec(line); match; match = IMAGE_REFERENCE.exec(line)) {
          var start = match.index;
          var end = start + match[0].length;

          if (column < start || column > end) { continue; }

          var target = match[2];

          /*
            Anything with a scheme is refused, and so is a protocol-relative URL.

            The page's own policy would block the fetch anyway, but relying on that alone is
            below this app's standard: the claim Marqora makes is that it never goes to the
            network, and a hover that would try is not made harmless by being stopped. This way
            it provably cannot, for the same reason the link checker refuses to verify an
            external URL.
          */
          var range = new state.monaco.Range(
            position.lineNumber, start + 1, position.lineNumber, end + 1);

          // Anything with a scheme is refused, and so is a protocol-relative URL or one climbing
          // out of the folder - see the note above. There is still a message to show if a check
          // found something, so the note is returned rather than the whole hover abandoned.
          var external = /^[a-z][a-z0-9+.-]*:/i.test(target)
            || target.indexOf('//') === 0
            || /(^|\/)\.\.(\/|$)/.test(target);

          if (external) {
            return notes.length ? { range: range, contents: notes } : null;
          }

          var absolute = state.documentBaseUrl + target.replace(/^\.\//, '');

          return {
            range: range,

            /*
              Message first, picture second, and nothing after them. Monaco renders these in
              order, so this is the one place deciding what a reader sees first - and it has to
              be the thing they cannot work out for themselves.

              The path used to be a third row and is gone. It was never worth its height: the
              pointer is resting on the text that contains it. And height is the scarce thing
              here, because .monaco-hover is overflow:hidden with a max-height the widget sets
              from whatever room is left in the pane - so anything that does not fit is not
              scrolled to, it is simply cut off. That is what took the bottom off the box.

              No "|width=" suffix on the image either. It sizes the element by putting a width
              attribute on it, which pins one axis and leaves app.css cropping the other - a
              portrait screenshot came out squashed. The stylesheet caps both axes with the
              dimensions left auto, which scales proportionally, and a small image is shown at
              its own size rather than stretched up to fill a number.
            */
            contents: notes.concat([{ value: '![](' + absolute + ')' }])
          };
        }

        // Not a reference this can preview - a reference-style link, or a target with a space in
        // it - but a check may still have something to say about it.
        return notes.length ? { range: finding.range, contents: notes } : null;
      }
    });
  }

  // An unclosed "](" or "!](" run at the caret: the opener, then whatever has been typed of the
  // path. The "!" is captured because it decides whether images alone are worth offering.
  var LINK_OPENER = /(!?)\[[^\]]*\]\(([^()\s]*)$/;

  var IMAGE_EXTENSION = /\.(png|jpe?g|gif|webp|avif|bmp|svg)$/i;

  /*
    Completion for the path half of a link or an image.

    Trigger characters rather than quick suggestions, and that is forced rather than chosen:
    quickSuggestions is off in this editor, deliberately, because a popup that opens while
    someone is writing prose is an interruption. suggestOnTriggerCharacters is a separate option
    and defaults on, so the list opens on the "(" that starts a path and on each "/" that walks
    into a folder, and stays quiet everywhere else.

    Candidates come from the host - the page cannot read a disk - and are already relative to the
    document, so what gets inserted resolves without anything here knowing where the file is.
  */
  function registerLinkCompletion(monaco) {
    monaco.languages.registerCompletionItemProvider('markdown', {
      /*
        The "(" opens the list and the "/" reopens it on the way into a folder.

        Those two are not enough on their own, and this used to rely on them. quickSuggestions is
        off in this editor - a popup that arrives while someone is writing prose is an
        interruption - so nothing reopens the list once it has been dismissed, and nothing offers
        it to a reader who arrived at the parentheses by any route other than typing the bracket
        just now. The list was there and almost nobody would meet it. wireLinkCompletionTriggers
        below is the other half.
      */
      triggerCharacters: ['(', '/'],

      provideCompletionItems: function (model, position) {
        var tab = state.tabs[state.activeTabId];
        if (!tab || !tab.linkTargets || !tab.linkTargets.length) { return { suggestions: [] }; }

        var upToCaret = model.getValueInRange(new state.monaco.Range(
          position.lineNumber, 1, position.lineNumber, position.column));

        var opener = LINK_OPENER.exec(upToCaret);
        if (!opener) { return { suggestions: [] }; }

        var imagesOnly = opener[1] === '!';
        var typed = opener[2];

        // Replace what has been typed of the path rather than appending to it, so Monaco can
        // filter as usual and picking an item cannot leave half of an old path behind.
        var range = new state.monaco.Range(
          position.lineNumber,
          position.column - typed.length,
          position.lineNumber,
          position.column);

        var suggestions = [];

        for (var i = 0; i < tab.linkTargets.length; i++) {
          var path = tab.linkTargets[i];
          var isImage = IMAGE_EXTENSION.test(path);

          // A link can point at anything; an image reference can only sensibly point at one.
          if (imagesOnly && !isImage) { continue; }

          var slash = path.lastIndexOf('/');

          suggestions.push({
            label: path,
            kind: monaco.languages.CompletionItemKind.File,
            insertText: path,
            range: range,
            detail: slash < 0 ? '' : path.slice(0, slash),

            // The document's own asset folder first: it is where anything this app wrote went,
            // so it is the likeliest answer and should not be sorted in among the rest.
            sortText: (path.indexOf('.assets/') >= 0 || path.indexOf('images/') === 0 ? '0' : '1') + path,

            // A thumbnail in the details pane, from the same machinery as the hover. The suggest
            // widget renders markdown through the same path, so this costs one more string.
            // Sized by app.css, not by a width attribute - see the hover above for why.
            documentation: isImage && state.documentBaseUrl
              ? { value: '![](' + state.documentBaseUrl + path + ')' }
              : undefined
          });
        }

        return { suggestions: suggestions };
      }
    });
  }

  /*
    The two ways the path list opens that its trigger characters cannot cover.

    Ctrl+Space is the gesture every editor uses for "complete this", and in a markdown document
    it had nothing to do at all - word-based suggestions are off, deliberately, because
    completing prose from the words already in the document is noise. Inside a link's parentheses
    there is now a real answer, so the key is worth having: it is the only way back once the list
    has been dismissed, and the only way in for someone who did not type the bracket a moment ago.

    Typing inside the parentheses reopens it too. Monaco fires a trigger character once, on the
    character itself, and never again - so a list dismissed with Escape, or one that closed
    because the caret moved, stayed closed however much more of the path got typed. Watching the
    content is what makes it behave like completion rather than like a one-shot popup.

    Both are narrow on purpose. The check is the same LINK_OPENER the provider uses, so the
    suggestion widget can only appear where the provider would have something to say; anywhere
    else in the document, typing does exactly what it did before.
  */
  function wireLinkCompletionKey(monaco) {
    // Registered once: Monaco binds addCommand keys for every editor at once. It acts on the
    // active half, which is the one with the keyboard when the key is pressed.
    state.editors.top.addCommand(
      monaco.KeyMod.CtrlCmd | monaco.KeyCode.Space,
      function () {
        // Silent outside a link target. A list of file names offered in the middle of a sentence
        // is worse than no list, and Ctrl+Space having no effect there is what it already did.
        if (atLinkTarget(state.editor)) { state.editor.trigger('marqora', 'editor.action.triggerSuggest', {}); }
      });
  }

  function wireLinkCompletionTriggers(editor) {
    editor.onDidChangeModelContent(function () {
      // Only while typing at the caret with nothing selected: a paste, an undo or a replace-all
      // is not somebody working their way along a path.
      if (state.suppressEditorEvents || !editor.hasTextFocus()) { return; }

      var selection = editor.getSelection();
      if (!selection || !selection.isEmpty()) { return; }

      if (atLinkTarget(editor)) { editor.trigger('marqora', 'editor.action.triggerSuggest', {}); }
    });
  }

  /// Whether the caret is inside the target half of a link or image reference.
  function atLinkTarget(editor) {
    var model = editor.getModel();
    var position = editor.getPosition();

    if (!model || !position) { return false; }

    var tab = state.tabs[state.activeTabId];
    if (!tab || !tab.linkTargets || !tab.linkTargets.length) { return false; }

    return LINK_OPENER.test(model.getValueInRange(new state.monaco.Range(
      position.lineNumber, 1, position.lineNumber, position.column)));
  }

  function registerHostShortcuts() {
    var monaco = state.monaco;

    HOST_SHORTCUTS.forEach(function (entry) {
      var binding = monaco.KeyCode[entry.code];

      if (typeof binding !== 'number') {
        report('warning', 'Shortcut key ' + entry.code + ' is not a monaco.KeyCode; skipped.');
        return;
      }

      if (entry.ctrl) { binding |= monaco.KeyMod.CtrlCmd; }
      if (entry.shift) { binding |= monaco.KeyMod.Shift; }
      if (entry.alt) { binding |= monaco.KeyMod.Alt; }

      // Once, on the top editor: Monaco binds addCommand keys for every editor at once, so a
      // second registration on the bottom editor would only replace this one.
      state.editors.top.addCommand(binding, function () { runShortcut(entry); });
    });

    /*
      The other half, for wherever in the page the keyboard is when the editor does not
      have it - the preview, the splitter, the article after a click on a heading.

      Bubble phase, and it stands down while the editor holds focus: Monaco has already run
      its own copy of the same entry and stopped the key before it could reach here, and the
      explicit check covers anything that slipped past it.
    */
    window.addEventListener('keydown', function (e) {
      if (e.metaKey) { return; }
      if (anyEditorHasFocus()) { return; }

      for (var i = 0; i < HOST_SHORTCUTS.length; i++) {
        var entry = HOST_SHORTCUTS[i];

        if (entry.keyCode ? e.keyCode !== entry.keyCode : e.code !== entry.code) { continue; }
        if (e.ctrlKey !== !!entry.ctrl) { continue; }
        if (e.shiftKey !== !!entry.shift) { continue; }
        if (e.altKey !== !!entry.alt) { continue; }

        e.preventDefault();
        runShortcut(entry);
        return;
      }
    });

    /*
      Escape that nothing in the page used is told to the host, which closes the review note
      under the pointer if one is open (CollapseHoveredNote) and otherwise does nothing. Only
      told, never taken: no preventDefault, and nothing here acts on it. Bubble phase and not
      while the editor holds focus, for the same reasons as the listener above, and not when
      something on the page has already answered the key.
    */
    window.addEventListener('keydown', function (e) {
      if (e.key !== 'Escape' || e.defaultPrevented) { return; }
      if (e.ctrlKey || e.shiftKey || e.altKey || e.metaKey) { return; }
      if (anyEditorHasFocus()) { return; }

      post('command', { name: 'escape' });
    });
  }

  function createEditor(monaco) {
    state.monaco = monaco;
    defineThemes(monaco);

    /*
      Kept as the options every editor shares, so the bottom half - made later, the first time
      any tab splits - starts out the same as the top. Every handler that changes one of these
      goes through setEditorOptions, which updates this as well as both editors.
    */
    state.editorOptions = {
      theme: monacoThemeName(),
      automaticLayout: true,
      fontFamily: getComputedStyle(document.documentElement).getPropertyValue('--mq-font-mono').trim(),
      fontSize: state.sourceFontBase * (state.sourceZoom / 100),
      lineNumbers: 'on',
      readOnly: false,
      domReadOnly: false,

      // The bookmark column. On by Monaco's default as well, and
      // said here so the gutter does not hang on a default.
      glyphMargin: true,
      wordWrap: 'on',
      wrappingIndent: 'same',
      minimap: { enabled: false },
      // Off, and not merely because nothing renders it. Sticky scroll is on by default in
      // Monaco, and it charges for itself whether or not it draws anything: the reveal
      // computation moves the target up by stickyScroll.maxLineCount lines - five - before
      // it works out where the top of the viewport should be. Nothing ever draws a sticky
      // header here, because markdown has no document-symbol provider and its only folding
      // is region markers, so those five lines were paid and never used. They are what left
      // a heading clicked in the outline sitting five lines below the top of the pane. See
      // scrollToLine, which asks for the top and now gets it.
      stickyScroll: { enabled: false },
      renderLineHighlight: 'line',

      /*
        Off, and the cushion below the last line comes from padding instead.

        Monaco's own version of this is a whole viewport of it: the last line can be scrolled
        all the way to the top, so a wheel at the end of a document buys a full screen of empty
        pane with a document still on show beside it. Scroll sync makes that worse rather than
        better, because the preview has nothing like a screenful of blank to spend keeping up.
        The reason anyone wants the option is much smaller than what it gives - room to work on
        the last line without it sitting on the frame - and padding.bottom is that room, exactly
        and no more. Five lines of it.

        The cost is that a heading in the final screenful can no longer be brought to the very
        top of the pane, so scrollToLine's revealRangeAtTop leaves those ones lower down. That
        is what every editor without this option does, and by then the whole tail of the
        document is on screen anyway.

        SOURCE_TRAILING_PADDING_PX is also the editor's whole overscroll now, and its bottom is
        where endPull brings the preview to its own. See editorMaxScrollTop.
      */
      scrollBeyondLastLine: false,
      smoothScrolling: true,
      cursorSmoothCaretAnimation: 'on',
      cursorBlinking: 'smooth',
      padding: { top: SOURCE_LEADING_PADDING_PX, bottom: SOURCE_TRAILING_PADDING_PX },
      renderWhitespace: 'selection',
      occurrencesHighlight: 'off',
      selectionHighlight: false,
      // Zoom is a host-level concept here, driven through the bridge so both panes
      // and the toolbar readout agree.
      mouseWheelZoom: false,
      unicodeHighlight: { ambiguousCharacters: false },
      bracketPairColorization: { enabled: false },
      guides: { indentation: false },
      quickSuggestions: false,

      /*
        No word-based completion.

        Monaco offers every word in every open document as a suggestion by default, and the path
        completion asks for suggestions inside "](" - where Monaco would merge the file names
        with every word in the document. The one place this editor completes anything is a path,
        and a path list with the document's vocabulary stirred into it is worse than no list.

        It is also what makes Ctrl+Space worth binding: with this off, that key has exactly one
        answer, and it is the right one.
      */
      wordBasedSuggestions: 'off',
      /*
        Let a hover escape the pane it is in.

        Monaco draws hovers as content widgets positioned inside the editor, and .mq-pane is
        overflow:hidden - so a marker hover near the right-hand edge was cut off at the
        splitter, with the rest of it drawn underneath. The splitter is position:relative with
        no z-index and comes after the source pane in the DOM, so it paints over anything the
        pane lets through.

        This switches the overflow-widget container to position:fixed, which is not clipped by
        an ancestor's overflow. It works here because nothing above the editor establishes a
        containing block for fixed elements - no transform, filter, will-change or contain on
        .mq-pane, .mq-root or body. The transforms in app.css are on the zoom badge and the
        boot spinner, neither of which is an ancestor.

        Not specific to spelling: document problems have always had hovers, and they were
        clipped the same way.
      */
      fixedOverflowWidgets: true,
      // Monaco's own context menu is off, and so is Chromium's. Both panes report the
      // right-click to the host instead, which puts a WinUI flyout up: one menu toolkit
      // for the whole app rather than three, and one place that decides how they look.
      // See wirePaneContextMenus below.
      contextmenu: false,
      // The vertical thumb always shows, as the preview's does: Monaco's default fades it
      // out when the pointer leaves, and the two panes side by side then looked as if one of
      // them had lost its place. The horizontal bar keeps the default; it only appears with
      // word wrap off.
      scrollbar: {
        vertical: 'visible',
        verticalScrollbarSize: 12,
        horizontalScrollbarSize: 12,
        useShadows: false
      }
    };

    var options = {};
    for (var key in state.editorOptions) {
      if (Object.prototype.hasOwnProperty.call(state.editorOptions, key)) { options[key] = state.editorOptions[key]; }
    }

    // No implicit model: each tab supplies its own, so the editor starts empty.
    options.model = null;
    options.ariaLabel = 'Markdown source';

    // Less top padding while the grip's band is above it; see topEditorPadding.
    options.padding = topEditorPadding(false);

    state.editors.top = monaco.editor.create(els.monacoHost, options);
    state.editor = state.editors.top;
    state.activeHalf = 'top';

    wireEditor(state.editors.top, 'top');
    wireShell(monaco);
    wireSourceSplitHandles();

    // Pulls the markdown grammar before the shell reports ready, so the first paint of a
    // large document is already tokenized rather than briefly plain.
    return monaco.editor.colorize('', 'markdown', {})
      .catch(function () { /* Warm-up only; a failure here is not interesting. */ })
      .then(function () {
        els.boot.classList.add('is-hidden');
        setTimeout(function () { els.boot.style.display = 'none'; }, 260);

        post('ready', { sourceFont: DEFAULT_FONTS.mono, previewFont: DEFAULT_FONTS.ui });

        reportResolvedFonts();
      });
  }

  /*
    The subscriptions one editor needs for itself: called for the top editor at startup and for
    the bottom one when it is made. Each acts on the editor it was given, and the ones that report
    to the host or move the preview stand down unless that editor is the active half - the other
    half's scroll or caret is its own business.
  */
  function wireEditor(editor, half) {
    var monaco = state.monaco;

    editor.onDidChangeModelContent(function () {
      updateWrapGlyphs();

      // Both halves see every edit, being on one model; one report is enough.
      if (editor !== state.editor) { return; }
      if (state.suppressEditorEvents) { return; }
      emitTextChange();
      emitStats();
      emitCaretState();
    });

    editor.onDidScrollChange(function (e) {
      updateWrapGlyphsFor(editor, half);

      // The inactive half scrolls on its own; the preview follows the active one.
      if (editor !== state.editor) { return; }

      // Anything but the echo of the preview placing the editor is the reader, and is owed a
      // sync once the preview lets go. A view mode change settling is neither, and has its own
      // placement. See missedSourceScroll.
      if (syncOwner === 'preview') {
        if (e.scrollTopChanged && !layingOutForModeSwitch && pendingModeSwitch === null
          && (placedEditorScrollTop === null || Math.abs(e.scrollTop - placedEditorScrollTop) > 1)) {
          missedSourceScroll = true;
        }
        return;
      }

      // The pane changing shape under a view mode change, not the reader moving. See
      // layingOutForModeSwitch.
      if (layingOutForModeSwitch) { return; }

      // The reader moved the source, so the place from before sync is theirs to lose.
      if (e.scrollTopChanged) { forgetPlaceBeforeSync(); }

      // Nor is a measurement. Once the pane is showing again Monaco renders it and reports the
      // scroll width it found, and a re-wrap reports a scroll height; the top line has not
      // moved in either. While a switch is settling only a moved top line outranks it -
      // anything else would cancel the placement and put the preview back under the source's
      // rule, a few pixels from where the anchor had it.
      if (pendingModeSwitch !== null && !e.scrollTopChanged) { return; }

      // Following scrolling, only a moved top line places the preview. A new line or a
      // re-wrap changes the scroll height and nothing else, and placing on it would throw
      // away the nudge that is keeping the caret in view while you type.
      if (followsScrolling() && !e.scrollTopChanged) {
        keepCaretInPreview();
        return;
      }

      cancelModeSwitch();
      syncEditorToPreview();
    });

    editor.onDidLayoutChange(function () { updateWrapGlyphsFor(editor, half); });

    editor.onDidChangeCursorPosition(function (e) {
      // An edit in the other half moves this half's caret along with the text; that is not the
      // reader going anywhere.
      if (editor !== state.editor) { return; }

      emitStats();
      highlightActiveBlock(e.position.lineNumber - 1);

      // The caret arriving in a table cell, however it got there - a click, an arrow, Insert Table
      // selecting the first heading: remember the cell's text, so leaving it by Tab or Enter can
      // tell whether it was edited. Typing stays in the same cell and keeps what was remembered.
      noteCaretCell(e.position);

      /*
        The caret is what the preview is anchored on while it is on screen, and a caret moved
        without scrolling - a click, an arrow within the pane, and every caret in a document
        that fits its pane - raises no scroll event. See sourcePlacement.

        Restoring a tab's view state sets a position too, and that is the caret being put back
        rather than moved, so it is left out by its source; focus is the test for everything
        else. Focus on the editor's widgets and not only its text, because Find Next with the
        find widget focused moves the caret from there, and the preview should follow it.
      */
      if (state.suppressEditorEvents || syncOwner === 'preview') { return; }
      if (e.source === 'restoreState') { return; }
      if (!editor.hasWidgetFocus()) { return; }

      forgetPlaceBeforeSync();

      // Following scrolling, a caret that moved without scrolling moves the preview only as
      // far as it must to stay in view. One that did scroll was placed by the scroll event.
      if (followsScrolling()) {
        keepCaretInPreview();
        return;
      }

      syncEditorToPreview();
    });

    // Selection rather than position: this also fires when a selection grows or shrinks
    // without the caret itself landing anywhere new, which changes what the toggles mean.
    editor.onDidChangeCursorSelection(function () {
      paintSelectionForegroundIn(editor);
      if (editor === state.editor) { emitCaretState(); }
    });

    /*
      Ctrl+Shift+Alt+C, Copy Table As at the caret. Not a HOST_SHORTCUTS entry: on a keyboard
      whose AltGr is Ctrl+Alt, Shift+AltGr+C types a letter (Ć in Polish), and only the key event
      can tell the two apart. The shortcut entries are run without their event, so this one reads
      its own and stands down for AltGr, leaving the letter to be typed.
    */
    editor.onKeyDown(function (e) {
      var key = e.browserEvent;

      if (!key || key.code !== 'KeyC' || !key.ctrlKey || !key.shiftKey || !key.altKey || key.metaKey) { return; }
      if (key.getModifierState && key.getModifierState('AltGraph')) { return; }

      e.preventDefault();
      e.stopPropagation();
      requestTableCopyAtCaret();
    });

    /*
      The host needs to know which pane the user is working in, so toolbar and keyboard zoom
      commands act on the pane the user is actually looking at. Remembered here as well, for the
      one thing this side decides by it: which pane a bookmark moves in split view with sync off.
      See revealBookmarkLine.

      Taking the keyboard is also what makes a half the active one: a click, a right-click, a
      gutter click or F6 all arrive here.
    */
    editor.onDidFocusEditorWidget(function () {
      var tab = state.activeTabId ? state.tabs[state.activeTabId] : null;
      var split = splitOf(tab);

      if (split) { split.sourceEverActive = true; }

      setActiveHalf(half);
      els.sourcePane.classList.remove('is-away');

      state.focusedPane = 'Source';
      post('paneFocused', { pane: 'Source' });
    });

    editor.onDidBlurEditorWidget(noteSourceFocusLeft);

    wireBookmarkGutter(monaco, editor);
    wireFormatBrush(editor);
    wireLinkCompletionTriggers(editor);
  }

  /*
    Everything wired once for the page, whichever editors exist: the keys, the language providers,
    the page's own listeners. Monaco's addCommand binds a key for every editor at once, so these
    are registered on the top editor only and act on state.editor - the active half - when they
    run. See the "split source" section.
  */
  function wireShell(monaco) {
    // Ctrl+S and friends belong to the host so they hit the same command pipeline as the
    // toolbar buttons. One table, bound to Monaco and to the page: see HOST_SHORTCUTS.
    registerHostShortcuts();
    registerImageHover(monaco);
    registerLinkCompletion(monaco);
    wireLinkCompletionKey(monaco);

    // The precondition leaves Enter alone wherever a widget owns it, so accepting a find
    // result or a suggestion still works.
    var authoringKey = 'editorTextFocus && !suggestWidgetVisible && !renameInputVisible && !inSnippetMode';

    // Inside a table Enter is the table's, with the table keys on; see "tables" below.
    state.editors.top.addCommand(monaco.KeyCode.Enter, function () {
      if (!tableEnter()) { continueList(); }
    }, authoringKey);

    /*
      Tab and Shift+Tab change list depth, and do whatever they always did everywhere else.

      Unlike Enter, these replace a real keybinding rather than intercepting the input path -
      a dynamic binding outranks the built-in tab and outdent commands - so the work can go to
      the host like every other formatting command. What cannot go to the host is the decision:
      the round trip returns long after the key would have acted, so whether to hand Tab back
      has to be answered here and now.

      The rule has to be the one the host uses, or the two disagree about the same selection.
      Falling through is the dangerous direction: Monaco's own tab indents every line of a
      multi-line selection, so a selection holding a paragraph and a list item would get tabs
      inserted where the command promises to do nothing. Swallowing the key when the host then
      declines costs nothing, so single-line non-list is the only case that falls through.
    */
    state.editors.top.addCommand(monaco.KeyCode.Tab, function () {
      if (!tableTab(1)) { indentList('md.increaseIndent', 'tab'); }
    }, authoringKey);

    state.editors.top.addCommand(monaco.KeyMod.Shift | monaco.KeyCode.Tab, function () {
      if (!tableTab(-1)) { indentList('md.decreaseIndent', 'outdent'); }
    }, authoringKey);

    /*
      The rest of the table keys. Each hands the key back to what it did before when the caret
      is not in a table: a new line, Monaco's insert-line-below and line moves. Alt+Left and
      Alt+Right have no meaning outside a table, so there they do nothing, as before.
    */
    state.editors.top.addCommand(monaco.KeyMod.Shift | monaco.KeyCode.Enter, function () {
      if (!tableLineBreak()) { state.editor.trigger('keyboard', 'type', { text: '\n' }); }
    }, authoringKey);

    state.editors.top.addCommand(monaco.KeyMod.CtrlCmd | monaco.KeyCode.Enter, function () {
      if (!tableRowBelow()) { state.editor.trigger('keyboard', 'editor.action.insertLineAfter', {}); }
    }, authoringKey);

    state.editors.top.addCommand(monaco.KeyMod.Alt | monaco.KeyCode.UpArrow, function () {
      if (!tableMoveRow(true)) { state.editor.trigger('keyboard', 'editor.action.moveLinesUpAction', {}); }
    }, authoringKey);

    state.editors.top.addCommand(monaco.KeyMod.Alt | monaco.KeyCode.DownArrow, function () {
      if (!tableMoveRow(false)) { state.editor.trigger('keyboard', 'editor.action.moveLinesDownAction', {}); }
    }, authoringKey);

    state.editors.top.addCommand(monaco.KeyMod.Alt | monaco.KeyCode.LeftArrow, function () {
      tableMoveColumn(true);
    }, authoringKey);

    state.editors.top.addCommand(monaco.KeyMod.Alt | monaco.KeyCode.RightArrow, function () {
      tableMoveColumn(false);
    }, authoringKey);

    /*
      Alt on its own puts the keyboard on the menu bar, the way a Windows menu has always
      behaved. It is what makes the Alt shortcuts findable at all: press one key, the menus
      light up, and the arrows take it from there without anyone having to know a letter.

      Watched here rather than left to the host because a bare modifier never reaches XAML
      while the editor holds the keyboard, and the editor is where the caret nearly always
      is. Monaco cannot bind a lone modifier either, so this listens to the page directly.
    */
    var altAlone = false;

    window.addEventListener('keydown', function (e) {
      // Alt with anything else is a shortcut, not a request for the menu bar.
      altAlone = e.key === 'Alt' && !e.ctrlKey && !e.shiftKey && !e.metaKey;
    }, true);

    window.addEventListener('keyup', function (e) {
      if (e.key === 'Alt' && altAlone) { post('command', { name: 'menu.focus' }); }
      altAlone = false;
    }, true);

    /*
      The Find family, which HOST_SHORTCUTS deliberately leaves out.

      Ctrl+F, Ctrl+H, F3, Shift+F3 and Ctrl+G belong to Monaco's own widgets while the
      editor holds the keyboard, so they are not registered over the top of it. That leaves
      them silent in the two places a reader actually is: preview view, where the source
      pane is display:none and Monaco holds nothing, and split view with the keyboard in the
      preview. The WebView owns the keyboard in both, so XAML never sees the press either,
      and searching what you are reading did nothing at all.

      runFindCommand brings the source pane back and puts the keyboard in it, which is the
      answer to the same key in both views: there is one editor, and it is what searches.

      Bubble phase like the table's own listener, so Monaco still wins whenever it holds the
      keyboard - it stops the keys it has handled before they reach the page.
    */
    window.addEventListener('keydown', function (e) {
      if (!state.editor || e.altKey || e.metaKey) { return; }

      // Belt and braces for the bubble-phase rule above: with the editor focused these
      // never arrive, and if one ever did it would be Monaco's press to answer, not ours.
      if (anyEditorHasFocus()) { return; }

      var command = null;

      if (e.ctrlKey && !e.shiftKey && e.code === 'KeyF') { command = 'find'; }
      else if (e.ctrlKey && !e.shiftKey && e.code === 'KeyH') { command = 'replace'; }
      else if (e.ctrlKey && !e.shiftKey && e.code === 'KeyG') { command = 'gotoLine'; }
      else if (!e.ctrlKey && e.code === 'F3') { command = e.shiftKey ? 'findPrevious' : 'findNext'; }

      if (!command) { return; }

      e.preventDefault();
      runFindCommand(command, findSeedFor(command));
    });

    /*
      Ctrl+A, for the pane the keyboard is in and no more of the page than that.

      The browser's own Select All takes the whole page, the source pane included even while
      Preview view hides it. Nothing then lets go of it: Monaco keeps its own selection and never
      touches the page's, so the source showed as selected after a switch to Split view, and so
      did every tab opened next.

      Bubble phase, so an editor that has the keyboard has already answered. A text box - the find
      widget's - keeps the key for its own text.
    */
    window.addEventListener('keydown', function (e) {
      if (!e.ctrlKey || e.shiftKey || e.altKey || e.metaKey || e.code !== 'KeyA') { return; }
      if (e.target.closest && e.target.closest('input, textarea')) { return; }

      e.preventDefault();
      if (!state.activeTabId || anyEditorHasFocus()) { return; }

      // With both showing and the keyboard in neither, the pane that last had it.
      var inSource = state.viewMode === 'Source'
        || (state.viewMode !== 'Preview'
          && (els.sourcePane.contains(e.target)
            || (!els.previewPane.contains(e.target) && state.focusedPane !== 'Preview')));

      if (inSource) { runEditorCommand('selectAll'); } else { selectAllInPreview(); }
    });

    // The pointer in the preview, which the editors' own focus event cannot report.
    els.previewPane.addEventListener('pointerdown', function () {
      state.focusedPane = 'Preview';
      post('paneFocused', { pane: 'Preview' });
    });

    // On the whole source pane, so Ctrl+wheel zooms over either half, or over the bar.
    wireCtrlWheelZoom(els.sourcePane, 'Source');
    wireCtrlWheelZoom(els.previewPane, 'Preview');

    wireImagePaste();
    wirePaneContextMenus();
  }

  // --------------------------------------------------------- edit commands

  /*
    The Edit menu's vocabulary, mapped onto Monaco's own actions. Keeping the mapping here
    rather than in the host means the menu stays free of editor implementation details.
  */
  var EDITOR_ACTIONS = {
    find: 'actions.find',
    replace: 'editor.action.startFindReplaceAction',
    findNext: 'editor.action.nextMatchFindAction',
    findPrevious: 'editor.action.previousMatchFindAction',
    gotoLine: 'editor.action.gotoLine',
    undo: 'undo',
    redo: 'redo'
  };

  /*
    Cut, copy and paste are deliberately absent from the table above.

    Monaco's clipboard actions go through document.execCommand, which a browser honours only
    during a trusted user gesture. A click on the native Edit menu arrives here as a bridge
    message carrying no user activation, so those actions silently do nothing. Typing Ctrl+C
    in the editor is a real gesture and works, which is exactly what makes the menu's silence
    easy to miss.

    The host therefore owns the clipboard: it asks for the selection, writes it to the
    Windows clipboard itself, and pushes text back in for a paste.
  */

  function currentSelectionText() {
    var editor = state.editor;
    if (!editor) { return ''; }

    var model = editor.getModel();
    var selection = editor.getSelection();

    if (!model || !selection || selection.isEmpty()) { return ''; }

    return model.getValueInRange(selection);
  }

  function deleteSelection() {
    var editor = state.editor;
    if (!editor) { return; }

    var selection = editor.getSelection();
    if (!selection || selection.isEmpty()) { return; }

    editor.executeEdits('marqora-cut', [{ range: selection, text: '', forceMoveMarkers: true }]);
  }

  /*
    Puts text in at the caret as one undoable edit, in this file's line endings.

    Both halves of that matter and neither used to happen. Without the undo stops Monaco
    coalesces the insert with whatever is typed next, so Ctrl+Z after a paste takes back the
    typing and leaves the pasted text sitting there. And the text arrives from the Windows
    clipboard, which nearly always carries CRLF, so it has to be brought back to plain
    newlines before being put into the model's endings - replacing \n directly would turn
    every CRLF into \r\r\n on a CRLF file.
  */
  function insertAtCursor(text) {
    var editor = state.editor;
    if (!editor) { return; }

    var model = editor.getModel();
    var selection = editor.getSelection();
    if (!model || !selection) { return; }

    var eol = model.getEOL();
    var body = String(text).replace(/\r\n?/g, '\n').replace(/\n/g, eol);

    editor.pushUndoStop();
    editor.executeEdits('marqora-paste', [{ range: selection, text: body, forceMoveMarkers: true }]);
    editor.pushUndoStop();

    editor.focus();
  }

  /*
    Replaces the whole document as one undoable edit.

    model.setValue would be simpler but throws the undo stack away, so a format could not be
    taken back with Ctrl+Z - which is the first thing anyone does after a formatter surprises
    them. executeEdits against the full range keeps the history, and the undo stops either
    side collapse the whole reformat into a single step.

    The cursor goes back to the same line afterwards, with its column clamped: the line it
    was sitting on may well have grown or shrunk.
  */
  function replaceAllText(id, text) {
    var tab = state.tabs[id];
    if (!tab || !tab.model) { return; }

    var model = tab.model;
    if (model.getValue() === text) { return; }

    var editor = state.editor;
    var isActive = id === state.activeTabId && editor;

    // Every half showing this document keeps its place, not only the active one. See
    // keepEditorPlaces.
    var places = isActive ? saveEditorPlaces(model) : [];

    /*
      Undo stops either side, whether or not this tab is the one on screen.

      editor.pushUndoStop only exists for the editor, and the editor is only ever attached to
      the active tab's model - so a background tab used to get the bare edit, which Monaco is
      then free to fold into whatever edit element that model already had open. One Ctrl+Z
      after switching to it could take back the rewrite *and* the last thing typed there.

      pushStackElement is the model's own version of the same thing, and closing the element on
      both sides is what makes "each document can be undone separately" true for every tab
      rather than only the visible one. Replace All says exactly that in its confirmation, and
      Format All has always meant it.
    */
    if (isActive) { editor.pushUndoStop(); } else { model.pushStackElement(); }

    model.pushEditOperations(
      [],
      [{ range: model.getFullModelRange(), text: text, forceMoveMarkers: true }],
      function () { return null; }
    );

    if (!isActive) { model.pushStackElement(); }

    if (isActive) {
      editor.pushUndoStop();
      restoreEditorPlaces(model, places);
    }
  }

  /*
    Where each editor showing a model is - caret line and column, and scroll - before a
    whole-document rewrite, and back afterwards with the line clamped to the new length. A
    rewrite replaces the full range, which would otherwise send every caret to the end and every
    scroll to wherever Monaco put it; with the source split that is two places lost, and the
    inactive half is the one the user is not looking at to notice.
  */
  function saveEditorPlaces(model) {
    var places = [];

    forEachEditor(function (editor) {
      if (editor.getModel() !== model) { return; }

      places.push({
        editor: editor,
        position: editor.getPosition(),
        scrollTop: editor.getScrollTop()
      });
    });

    return places;
  }

  function restoreEditorPlaces(model, places) {
    places.forEach(function (place) {
      var editor = place.editor;
      if (editor.getModel() !== model) { return; }

      if (place.position) {
        var line = Math.min(place.position.lineNumber, model.getLineCount());
        var column = Math.min(place.position.column, model.getLineMaxColumn(line));
        editor.setPosition({ lineNumber: line, column: column });
      }

      editor.setScrollTop(place.scrollTop);
    });
  }

  /// The zero-based line range the user has selected, or null when nothing is selected.
  function selectedLineRange() {
    var editor = state.editor;
    if (!editor) { return null; }

    var selection = editor.getSelection();
    if (!selection || selection.isEmpty()) { return null; }

    // A selection ending at column 1 stops before that line rather than on it.
    var endLine = selection.endColumn === 1 && selection.endLineNumber > selection.startLineNumber
      ? selection.endLineNumber - 1
      : selection.endLineNumber;

    return { startLine: selection.startLineNumber - 1, endLine: endLine - 1 };
  }

  /*
    The selection with column precision, plus as much of the document as the command asked for.

    The host's copy of the document trails the editor by a debounce interval, so an
    authoring command that computed against it would act on text one keystroke out of
    date. Sending the lines along with the selection closes that gap, and a line of margin
    either side is what the block commands need to tell whether they already have a blank
    line to sit beside.

    A "document" scope sends the whole thing. List indenting needs it: the parent item, the
    subtree that travels with a move and the fences that say which lines are code are all at
    unknown distances. A wider margin would not do - a scan that ran off the edge of one cannot
    tell that from reaching the end of the file, so it would half-move a subtree and say nothing.

    The version id goes along too. It comes back with the edits, and applyEdits refuses a batch
    whose document has moved on since; see there for why that matters more than it used to.

    Monaco counts lines and columns from one; the host counts from zero throughout.
  */
  function editContext(payload) {
    var requestId = payload && payload.requestId;
    var editor = state.editor;
    var model = editor && editor.getModel();
    var selection = editor && editor.getSelection();

    if (!model || !selection) { return { requestId: requestId }; }

    var whole = payload && payload.scope === 'document';
    var first = whole ? 1 : Math.max(1, selection.startLineNumber - 1);
    var last = whole ? model.getLineCount() : Math.min(model.getLineCount(), selection.endLineNumber + 1);
    var lines = [];

    for (var i = first; i <= last; i++) {
      lines.push(model.getLineContent(i));
    }

    return {
      requestId: requestId,
      firstLine: first - 1,
      lines: lines,
      documentId: state.activeTabId,
      version: model.getVersionId(),
      startLine: selection.startLineNumber - 1,
      startColumn: selection.startColumn - 1,
      endLine: selection.endLineNumber - 1,
      endColumn: selection.endColumn - 1
    };
  }

  /*
    Applies a batch of edits as one undoable step.

    Every edit is addressed against the document as the host saw it, so they all go in at
    once rather than one after another. The undo stops either side collapse the batch into
    a single Ctrl+Z, the same way a reformat does.
  */
  /*
    Whether the document the host means is the one in the editor. Every write the host sends
    was decided about one document, and a tab switched while the host was busy (reading the
    clipboard, saving a picture, working out an edit) would otherwise take it. Reported when it
    is not, so a dropped write leaves a line in the log.
  */
  function isInFront(documentId) {
    var editor = state.editor;
    var model = editor && editor.getModel();
    var target = state.tabs[documentId];

    if (model && target && target.model === model) { return true; }

    report('warning', 'An edit was dropped: its document is no longer in front.');
    return false;
  }

  function applyEdits(edits, selection, version, documentId) {
    var editor = state.editor;
    var model = editor && editor.getModel();

    if (!model || !edits || !edits.length) { return false; }

    /*
      The document first. The version below counts each model's own changes, so two documents
      can easily stand at the same number, and a tab switched while the host was working would
      otherwise take the other one's edits.
    */
    if (!isInFront(documentId)) { return false; }

    /*
      Every edit is an absolute range against the document the host was shown, so a batch that
      arrives after the user has typed would write in the wrong places. The host cannot prevent
      that - it is a round trip, and the keyboard does not wait - but it can be told to drop the
      result instead of corrupting the line.

      It stayed theoretical while every authoring command was a deliberate chord. Tab is not:
      it auto-repeats, so a held key would otherwise open a fresh request every few milliseconds,
      each one computed against text its predecessor was about to change.
    */
    if (version && model.getVersionId() !== version) {
      editor.focus();
      return false;
    }

    var eol = model.getEOL();
    var operations = [];

    for (var i = 0; i < edits.length; i++) {
      var edit = edits[i];

      operations.push({
        range: new state.monaco.Range(
          edit.startLine + 1, edit.startColumn + 1, edit.endLine + 1, edit.endColumn + 1),
        // The host works in plain newlines and knows nothing about this file's endings.
        text: String(edit.text).replace(/\n/g, eol),
        forceMoveMarkers: true
      });
    }

    editor.pushUndoStop();

    /*
      Checked, because executeEdits reports a refusal by returning false rather than by
      throwing. Monaco's readOnly option is one thing that makes it refuse - and it blocks
      only this route, leaving model.pushEditOperations, which is how the formatter, Replace
      All and a reload write, working exactly as before. An unchecked call therefore looked
      identical from the host's side whether the batch landed or vanished.
    */
    var applied = editor.executeEdits('marqora-authoring', operations);

    if (!applied) {
      report(
        'warning',
        'The editor refused an authoring edit.',
        operations.length + ' edit(s) were dropped');
    }

    editor.pushUndoStop();

    if (applied && selection) {
      editor.setSelection(new state.monaco.Selection(
        selection.startLine + 1, selection.startColumn + 1,
        selection.endLine + 1, selection.endColumn + 1));
    }

    editor.focus();

    return !!applied;
  }

  // indent, marker, ordered digits, ordered delimiter, task box, gap, content.
  var LIST_ITEM = /^(\s*)([-*+]|(\d+)([.)]))(\s+\[([ xX])\])?(\s+)(.*)$/;

  /*
    Whether an ordered item is repeating the number of the item above it.

    Two siblings carrying the same number is the "1. 1. 1." shorthand: the author leaves the
    counting to the renderer, which numbers the items in order whatever the source says, so
    an item can be dropped in the middle without renumbering the rest of the list by hand.
    Enter on such a pair carries the number across rather than stepping past it.

    Read out of the buffer rather than held as a mode, which is what makes it work on a
    document opened fresh: Enter in the middle of a list that already repeats gets the
    repeat, with nothing to switch on first and no state to have got wrong.

    The sibling is the first item found at this indent. Deeper lines are skipped, since a
    nested list and a continuation paragraph both belong to the item above rather than being
    it; a shallower item or anything at the left margin means this item has stepped out of
    the run, and ends the search with no pattern. Lazy continuation - a wrapped line sitting
    at the left margin - therefore reads as the end of the list, which is the same call
    RenumberOrderedLists makes on the host side.
  */
  function repeatsPreviousNumber(model, lineNumber, indent, digits, delimiter) {
    var blanks = 0;

    for (var n = lineNumber - 1; n >= 1; n--) {
      var text = model.getLineContent(n);

      if (!text.trim()) {
        // One blank line inside a list is a loose list, not the end of it. Two is.
        if (++blanks > 1) { return false; }

        continue;
      }

      blanks = 0;

      var above = LIST_ITEM.exec(text);
      var aboveIndent = (above ? above[1] : /^\s*/.exec(text)[0]).length;

      if (aboveIndent > indent) { continue; }

      // The delimiter has to match as well: CommonMark starts a new list when it changes,
      // so "1." above "1)" is two lists that each begin at one, not a repeat.
      return !!above && aboveIndent === indent
        && above[3] === digits && above[4] === delimiter;
    }

    return false;
  }

  /*
    Carries a list on to the next line when Enter is pressed inside one.

    This is the one authoring behavior the host cannot own. The decision depends on the
    line the caret is on at the instant the key goes down, and a round trip to the host
    would arrive after the newline had already been typed.
  */
  function continueList() {
    var editor = state.editor;
    var model = editor && editor.getModel();
    var selection = editor && editor.getSelection();

    if (!model || !selection) { return; }

    var line = model.getLineContent(selection.startLineNumber);
    var match = LIST_ITEM.exec(line);

    // Not in a list, the selection spans lines, or the preference is off: whatever Enter
    // normally does, including auto-indent, is what should happen. The command stays bound
    // either way rather than being unbound and rebound, so there is one code path to reason
    // about and no window in which Enter belongs to nobody.
    if (!state.continueLists || !match || selection.startLineNumber !== selection.endLineNumber) {
      editor.trigger('keyboard', 'type', { text: '\n' });
      return;
    }

    var content = match[8];

    // Enter on an item with nothing in it ends the list rather than making another one.
    if (!content) {
      editor.executeEdits('marqora-authoring', [{
        range: new state.monaco.Range(
          selection.startLineNumber, 1, selection.startLineNumber, line.length + 1),
        text: '',
        forceMoveMarkers: true
      }]);
      return;
    }

    var task = match[5];
    var ordered = match[3];
    var marker;

    if (!ordered) {
      marker = match[2];
    } else if (state.repeatListNumbers && repeatsPreviousNumber(
      model, selection.startLineNumber, match[1].length, ordered, match[4])) {
      // Carried across as the digits that were written rather than as a number, so 01)
      // stays 01) instead of arriving back as 1).
      marker = ordered + match[4];
    } else {
      marker = String(parseInt(ordered, 10) + 1) + match[4];
    }

    // A carried-over task box starts unticked however the one above it was left.
    var prefix = match[1] + marker + (task ? ' [ ] ' : match[7]);

    editor.executeEdits('marqora-authoring', [{
      range: selection,
      text: model.getEOL() + prefix,
      forceMoveMarkers: true
    }]);
  }

  /*
    Whether the selection touches a list item, which is the question Tab has to answer before
    it decides whether to act or to behave like a tab key.

    The host is the authority on this - it has the whole document and the same fence scanner the
    style checks use - but the gate cannot wait for a round trip, so this is the cheap version of
    the same rule: count fences on the way down, then read the lines the selection covers. The
    worst a disagreement costs is a swallowed Tab or a stray one, never a wrong edit.

    Fences are worth the walk rather than reading the line alone. A markdown editor is full of
    code blocks containing markdown, and "- foo" inside one is a line of code; without this the
    host would decline and the key would vanish instead of inserting a tab.
  */
  function selectionOnList(model, selection) {
    // A selection ending at column 1 stops before that line rather than on it.
    var last = selection.endColumn === 1 && selection.endLineNumber > selection.startLineNumber
      ? selection.endLineNumber - 1
      : selection.endLineNumber;
    var fence = null;

    for (var n = 1; n <= last; n++) {
      var text = model.getLineContent(n);
      var rule = /^\s{0,3}(```+|~~~+)/.exec(text);

      if (fence) {
        if (rule && rule[1].charAt(0) === fence) { fence = null; }
        continue;
      }

      if (rule) { fence = rule[1].charAt(0); continue; }

      if (n >= selection.startLineNumber && LIST_ITEM.test(text)) { return true; }
    }

    return false;
  }

  /*
    Tab and Shift+Tab: change list depth, or hand the key back.

    Handing it back is the dangerous direction, which is why the test is "does the selection
    touch a list item" and not "is the caret on one". Monaco's own tab indents every line of a
    multi-line selection, so a selection holding a paragraph and a list item would come back with
    tabs inserted where the command promises to do nothing at all. Swallowing a key the host then
    declines costs nothing by comparison.
  */
  function indentList(command, fallback) {
    var editor = state.editor;
    var model = editor && editor.getModel();
    var selection = editor && editor.getSelection();

    if (!model || !selection) { return; }

    if (!selectionOnList(model, selection)) {
      editor.trigger('keyboard', fallback, {});
      return;
    }

    post('command', { name: command });
  }

  // ---- tables

  /*
    The table keys: inside a pipe table, Tab and Shift+Tab move between cells, Enter moves down a
    row, Shift+Enter writes a line break in the cell, Ctrl+Enter adds a row below, and Alt with an
    arrow moves a row or a column. Outside a table every one of them does what it did before.

    Moving is done here and at once, and so is everything the key itself writes - an empty row,
    a <br> - at the caret as it stands, the way a paste is. Those are the keys people type straight
    after, and as a round trip to the host the first letter typed would change the document under
    the request, which the version check then drops: the row would never appear and the letters
    would land in the cell before. Everything else that changes a table's text is computed by the
    host from its own table model (MarkdownTable), and table-cells.js reads tables by the same rules.

    Lining a table up is the host's too, asked for as the caret leaves a cell whose text changed.
    It comes back as edits to the spaces around cells and no selection, so the caret, a selected
    cell or a bookmark stays where it is by then. Moving through a table that was not edited
    never asks, so a table nobody typed in is never rewritten, and a read-only document never
    asks at all.
  */

  // The cell the caret came into, and its text then: what "the cell changed" is measured from.
  var tableEntry = null;

  function tableKeysOn() {
    return state.tableEditingKeys && !!window.mqTableCells;
  }

  function editorIsReadOnly() {
    var editor = state.editor;

    return !editor || editor.getOption(state.monaco.editor.EditorOption.readOnly);
  }

  /*
    The table the caret is in, read fresh, with the row and cell it is on. Null for anything the
    keys do not act on: no table, more than one cursor, a selection over several lines.
  */
  function tableHere() {
    var editor = state.editor;
    var model = editor && editor.getModel();

    if (!model || !tableKeysOn()) { return null; }

    var selections = editor.getSelections();

    if (!selections || selections.length !== 1 || selections[0].startLineNumber !== selections[0].endLineNumber) {
      return null;
    }

    var selection = selections[0];
    var index = selection.positionLineNumber - 1;
    var table = window.mqTableCells.tableAt(
      function (i) { return model.getLineContent(i + 1); }, model.getLineCount(), index);

    if (!table) { return null; }

    var rowIndex = index - table.header;
    var row = table.rows[rowIndex];

    return {
      editor: editor,
      model: model,
      table: table,
      rowIndex: rowIndex,
      row: row,
      cell: window.mqTableCells.cellAt(row, selection.positionColumn - 1),
      readOnly: editorIsReadOnly()
    };
  }

  // Remembers the cell the caret is in and its text, for cellChanged.
  function noteTableCell(model, lineNumber, cellIndex) {
    var row = window.mqTableCells && window.mqTableCells.readRow(model.getLineContent(lineNumber));

    tableEntry = row
      ? { model: model, line: lineNumber, cell: cellIndex, text: (row.cells[cellIndex] || {}).text }
      : null;
  }

  // The same for a caret that moved by any other way. A move within the remembered cell keeps it.
  function noteCaretCell(position) {
    var model = state.editor && state.editor.getModel();
    var text = model ? model.getLineContent(position.lineNumber) : '';

    if (!model || !tableKeysOn() || text.indexOf('|') < 0) {
      tableEntry = null;
      return;
    }

    var row = window.mqTableCells.readRow(text);

    if (!row) { tableEntry = null; return; }

    var cell = window.mqTableCells.cellAt(row, position.column - 1);

    if (tableEntry && tableEntry.model === model && tableEntry.line === position.lineNumber && tableEntry.cell === cell) {
      return;
    }

    noteTableCell(model, position.lineNumber, cell);
  }

  // Whether the caret's cell holds different text from when the caret came into it.
  function cellChanged(here) {
    if (!tableEntry || tableEntry.model !== here.model || tableEntry.line !== here.row.line + 1
      || tableEntry.cell !== here.cell) {
      return false;
    }

    var cell = here.row.cells[here.cell];

    return !!cell && cell.text !== tableEntry.text;
  }

  // Asks the host to line the table up, unless the preference is off or nothing may be written.
  function requestTableAlign(header) {
    if (!state.alignTablesAsYouType || editorIsReadOnly()) { return; }

    post('command', { name: 'table.Align@' + header });
  }

  // Puts the caret in a cell: its text selected, or just inside it when it is empty.
  function selectTableCell(editor, model, lineNumber, cellIndex) {
    var row = window.mqTableCells.readRow(model.getLineContent(lineNumber));

    if (!row) { return; }

    var index = Math.max(0, Math.min(cellIndex, row.cells.length - 1));
    var cell = row.cells[index];
    var monaco = state.monaco;
    var selection = cell.text
      ? new monaco.Selection(lineNumber, cell.textStart + 1, lineNumber, cell.textEnd + 1)
      : new monaco.Selection(lineNumber, Math.min(cell.start + 1, cell.end) + 1, lineNumber, Math.min(cell.start + 1, cell.end) + 1);

    editor.setSelection(selection);
    editor.revealPositionInCenterIfOutsideViewport(selection.getPosition());
    noteTableCell(model, lineNumber, index);
  }

  /*
    An empty row as wide as the header's cells, so a lined-up table stays lined up without the
    host. Written with the header's own prefix: its indent and quote markers.
  */
  function emptyTableRow(table) {
    var header = table.rows[0];
    var columns = window.mqTableCells.columnCount(table);
    var text = header.prefix + '|';

    for (var c = 0; c < columns; c++) {
      var cell = header.cells[c];

      text += new Array(Math.max(3, cell ? cell.end - cell.start : 5) + 1).join(' ') + '|';
    }

    return text;
  }

  // Puts an empty row in under line `afterLine` (one-based) and the caret in its cell `cellIndex`.
  function insertTableRow(here, afterLine, cellIndex) {
    var editor = here.editor;
    var model = here.model;
    var end = model.getLineMaxColumn(afterLine);

    editor.pushUndoStop();
    editor.executeEdits('marqora-table', [{
      range: new state.monaco.Range(afterLine, end, afterLine, end),
      text: model.getEOL() + emptyTableRow(here.table),
      forceMoveMarkers: false
    }]);
    editor.pushUndoStop();

    selectTableCell(editor, model, afterLine + 1, cellIndex);
  }

  // Tab and Shift+Tab. True when the key was the table's.
  function tableTab(step) {
    var here = tableHere();

    if (!here) { return false; }

    var table = here.table;
    var changed = cellChanged(here);
    var order = [];

    // Every cell, row by row, without the divider.
    table.rows.forEach(function (row, r) {
      if (r === 1) { return; }

      for (var c = 0; c < row.cells.length; c++) { order.push({ row: r, cell: c }); }
    });

    var rowIndex = here.rowIndex === 1 ? 0 : here.rowIndex;
    var at = -1;

    for (var i = 0; i < order.length; i++) {
      if (order[i].row === rowIndex && order[i].cell === Math.min(here.cell, table.rows[rowIndex].cells.length - 1)) { at = i; }
    }

    var next = at + step;

    if (next >= 0 && next < order.length) {
      var target = order[next];

      selectTableCell(here.editor, here.model, table.rows[target.row].line + 1, target.cell);
    } else if (next >= order.length && !here.readOnly) {
      // Past the last cell: a new row, and the caret in its first cell.
      insertTableRow(here, table.last + 1, 0);
    }

    if (changed) { requestTableAlign(table.header); }

    return true;
  }

  // Enter. True when the key was the table's.
  function tableEnter() {
    var here = tableHere();

    if (!here) { return false; }

    var table = here.table;
    var changed = cellChanged(here);
    var isLast = here.row.line === table.last;
    var isBody = here.rowIndex >= 2;

    if (isBody && isLast && here.row.cells.every(function (c) { return !c.text; })) {
      // An empty last row: Enter leaves the table. The row becomes the blank line a table needs
      // after it, and the caret goes there.
      if (!here.readOnly) {
        var line = here.row.line + 1;

        here.editor.pushUndoStop();
        here.editor.executeEdits('marqora-table', [{
          range: new state.monaco.Range(line, 1, line, here.model.getLineMaxColumn(line)),
          text: '',
          forceMoveMarkers: true
        }]);
        here.editor.pushUndoStop();
        here.editor.setSelection(new state.monaco.Selection(line, 1, line, 1));
        tableEntry = null;
      }

      return true;
    }

    if (isLast || (here.rowIndex <= 1 && table.rows.length === 2)) {
      if (!here.readOnly) { insertTableRow(here, table.last + 1, here.cell); }
    } else {
      var target = here.rowIndex <= 1 ? table.rows[2] : table.rows[here.rowIndex + 1];

      selectTableCell(here.editor, here.model, target.line + 1, here.cell);
    }

    if (changed) { requestTableAlign(table.header); }

    return true;
  }

  // Shift+Enter: a line break inside the cell. True when the key was the table's.
  function tableLineBreak() {
    var here = tableHere();

    if (!here || here.rowIndex === 1) { return false; }

    if (!here.readOnly) {
      here.editor.pushUndoStop();
      here.editor.executeEdits('marqora-table', [{
        range: here.editor.getSelection(),
        text: '<br>',
        forceMoveMarkers: true
      }]);
      here.editor.pushUndoStop();
    }

    return true;
  }

  // Ctrl+Enter: an empty row below this one, or the first body row from the header.
  function tableRowBelow() {
    var here = tableHere();

    if (!here) { return false; }

    if (!here.readOnly) {
      var after = here.rowIndex <= 1 ? here.table.divider + 1 : here.row.line + 1;

      insertTableRow(here, after, here.cell);
    }

    return true;
  }

  /*
    Alt+Up and Alt+Down move a body row with the editor's own line move, which carries a
    bookmark with the line, and never above the divider or out of the table.
  */
  function tableMoveRow(up) {
    var here = tableHere();

    if (!here) { return false; }

    var first = here.table.divider + 1;
    var canMove = here.rowIndex >= 2 && !here.readOnly
      && (up ? here.row.line > first : here.row.line < here.table.last);

    if (canMove) {
      here.editor.trigger('keyboard', up ? 'editor.action.moveLinesUpAction' : 'editor.action.moveLinesDownAction', {});
    }

    return true;
  }

  // Two or more lines with a tab in the first: what cells copied from a spreadsheet look like.
  function looksLikeCells(text) {
    var lines = String(text).replace(/\r?\n$/, '').split(/\r?\n/);

    return lines.length >= 2 && lines[0].indexOf('\t') >= 0;
  }

  // Whether the caret is in a table, or inside a fenced code block, counting fences from the top.
  function caretInCodeOrTable() {
    var model = state.editor && state.editor.getModel();
    var position = state.editor && state.editor.getPosition();

    if (!model || !position) { return false; }

    var getLine = function (i) { return model.getLineContent(i + 1); };

    if (window.mqTableCells && window.mqTableCells.tableAt(getLine, model.getLineCount(), position.lineNumber - 1)) {
      return true;
    }

    var fence = null;

    for (var n = 1; n < position.lineNumber; n++) {
      var rule = /^\s{0,3}(```+|~~~+)/.exec(model.getLineContent(n));

      if (!rule) { continue; }

      if (fence === null) { fence = rule[1].charAt(0); } else if (rule[1].charAt(0) === fence) { fence = null; }
    }

    return fence !== null;
  }

  // Alt+Left and Alt+Right: the host moves the column, alignment and all.
  function tableMoveColumn(left) {
    var here = tableHere();

    if (!here) { return false; }

    if (!here.readOnly) {
      post('command', { name: left ? 'table.MoveColumnLeft' : 'table.MoveColumnRight' });
    }

    return true;
  }

  /*
    Copies the preview's markup with every style written onto the elements themselves.

    Word applies the formatting a tag implies -- bold is bold, a table is a table -- but it
    will not be relied on to parse a stylesheet. Its CSS support predates most of what
    app.css uses, and anything carried by a class rather than a tag arrives unstyled, which
    is every callout color, every code background and the whole of the syntax
    highlighting.

    So the browser is asked instead. The preview is already laid out with the real CSS
    applied, so getComputedStyle knows the answer for every element; writing those values
    into style attributes leaves markup that needs no stylesheet at all.
  */
  var INLINE_STYLE_PROPERTIES = [
    'color', 'background-color',
    'font-family', 'font-size', 'font-style', 'font-weight', 'font-variant',
    'text-decoration-line', 'text-align', 'line-height', 'white-space', 'vertical-align',
    'margin-top', 'margin-right', 'margin-bottom', 'margin-left',
    'padding-top', 'padding-right', 'padding-bottom', 'padding-left',
    'border-top-width', 'border-top-style', 'border-top-color',
    'border-right-width', 'border-right-style', 'border-right-color',
    'border-bottom-width', 'border-bottom-style', 'border-bottom-color',
    'border-left-width', 'border-left-style', 'border-left-color',
    'list-style-type'
  ];

  /*
    The box round each raw HTML block - its borders, its fill and its padding - as the page
    computed them, for the Word export.

    Word has no home for a block of HTML and writes its words as plain paragraphs. The box is
    the part of its look a paragraph can carry: borders and shading. Measured here rather than
    read from the markup in C#, so a var(), a named color, an hsl() or a class all arrive
    resolved. Every color is opaque #rrggbb, blended over white where it had an alpha: Word's
    shading has none. These are the author's colors, not the theme's.

    Only the block's own element - the one straight after its source-line marker - and only
    when it draws something. Read from the live page, because a clone has no computed style,
    and matched to the clone by order; the clone keeps every marker the page has.
  */
  function htmlBlockBoxes(root) {
    return Array.prototype.map.call(root.querySelectorAll('.mq-src-marker + *'), function (block) {
      var style = getComputedStyle(block);
      var parts = [];

      ['top', 'right', 'bottom', 'left'].forEach(function (side) {
        var width = parseFloat(style.getPropertyValue('border-' + side + '-width')) || 0;
        var line = style.getPropertyValue('border-' + side + '-style');
        var color = opaqueHex(style.getPropertyValue('border-' + side + '-color'));

        if (width > 0 && line !== 'none' && line !== 'hidden' && color) {
          parts.push('border-' + side + ':' + width + 'px ' + line + ' ' + color);
        }
      });

      var fill = opaqueHex(style.backgroundColor);

      if (fill && fill !== '#ffffff') { parts.push('background:' + fill); }

      if (parts.length > 0) {
        parts.push('padding-left:' + (parseFloat(style.paddingLeft) || 0) + 'px');
      }

      return parts.join(';');
    });
  }

  function stampHtmlBlockBoxes(markup, boxes) {
    var blocks = markup.querySelectorAll('.mq-src-marker + *');

    if (blocks.length !== boxes.length) { return; }

    for (var i = 0; i < blocks.length; i++) {
      if (boxes[i]) { blocks[i].setAttribute('data-mq-box', boxes[i]); }
    }
  }

  /// A computed color as #rrggbb over white, or null for a transparent one.
  function opaqueHex(color) {
    var m = /rgba?\(\s*([\d.]+)[,\s]+([\d.]+)[,\s]+([\d.]+)(?:\s*[,/]\s*([\d.]+%?))?\s*\)/.exec(color || '');

    if (!m) { return null; }

    var alpha = m[4] === undefined ? 1
      : (m[4].slice(-1) === '%' ? parseFloat(m[4]) / 100 : parseFloat(m[4]));

    if (!(alpha > 0)) { return null; }

    return '#' + [m[1], m[2], m[3]].map(function (channel) {
      var over = Math.round(parseFloat(channel) * alpha + 255 * (1 - alpha));
      return ('0' + Math.max(0, Math.min(255, over)).toString(16)).slice(-2);
    }).join('');
  }

  // Inherited properties are only worth writing when they differ from the parent, which
  // keeps the markup from repeating the body font on every span in the document.
  var INHERITED_PROPERTIES = {
    'color': true, 'font-family': true, 'font-size': true, 'font-style': true,
    'font-weight': true, 'font-variant': true, 'text-align': true, 'line-height': true,
    'white-space': true, 'list-style-type': true
  };

  // Values that mean "nothing here", not worth the bytes.
  var EMPTY_VALUES = {
    'none': true, '0px': true, 'normal': true, 'auto': true,
    'rgba(0, 0, 0, 0)': true, 'transparent': true
  };

  /*
    An equation reduced to its MathML, for the clipboard.

    KaTeX renders every equation twice and ships both. .katex-mathml holds real MathML and is
    hidden by a clip-path; .katex-html is the visible one, built from absolutely positioned
    spans measured in ems. A paste carries both, and Word can use neither as it stands: the
    positioned spans have no positioning to fall back on and collapse into overlapping glyphs,
    while the MathML that would have worked is clipped to a single pixel. What arrives is a
    scramble with an invisible correct answer inside it.

    Word 2013 and later convert MathML into their own equation format on paste. So dropping
    the visual copy and unwrapping the hidden one hands over the one form the destination can
    read - and hands it over as an equation the recipient can edit, rather than a picture of
    one. Nothing is converted here; both renderings were already in the markup.

    Clipboard only, and that is the point of it being here rather than in updatePreview. The
    preview, the printer, an exported HTML file and a Folio all want the visual rendering:
    a browser lays that out exactly as KaTeX intended, and its MathML support is the weaker
    of the two.
  */
  function withMathmlOnly(root) {
    var equations = root.querySelectorAll('.katex');

    for (var i = 0; i < equations.length; i++) {
      var equation = equations[i];
      var math = equation.querySelector('.katex-mathml math');

      // No MathML to promote: a KaTeX built with output:'html', or half an equation caught
      // by a selection that started inside it. Left exactly as it is, which is today's
      // behavior, rather than deleting the one copy of the math that did come across.
      if (!math || !equation.parentNode) { continue; }

      equation.parentNode.insertBefore(math, equation);
      equation.parentNode.removeChild(equation);
    }

    return root;
  }

  function withInlineStyles(source) {
    // The clone is measured rather than the original, so the live preview is never touched.
    // It has to be in the document for getComputedStyle to have anything to say, and it
    // keeps mq-preview so the same rules apply to it.
    var stage = document.createElement('div');
    stage.className = 'mq-preview';
    stage.setAttribute('aria-hidden', 'true');
    stage.style.cssText = 'position:absolute;left:-99999px;top:0;width:46em;';
    stage.innerHTML = source.innerHTML;

    /*
      Light for the duration, whatever the app is showing.

      The palette lives on :root, so anything measured while the app is dark comes back as
      light text on a dark ground -- which would then be pasted into somebody's white
      document. The exports have always pinned light for the same reason; this is that rule
      applied to the clipboard, which now takes its colors from the page rather than from
      a stylesheet that could be pinned on the host side.

      The document's color theme and its code colors come along without being asked: both
      are keyed on data-theme as well - see color-theme.js - so the flip below is all it takes
      for the measuring to read the light palette.

      Restored before returning, and no paint happens in between, so nothing flickers.
    */
    var root = document.documentElement;
    var theme = root.getAttribute('data-theme');
    root.setAttribute('data-theme', 'light');

    // And in the export theme: the copy leaves the app, and Preferences may have named a theme
    // for exports that is not the one on screen. Put back with the rest, below.
    var exportTheme = state.colorThemes[state.exportColorTheme];
    if (exportTheme) { window.mqColorTheme.apply(exportTheme, exportTheme, 'copy|' + state.colorThemesRevision + '|' + state.exportColorTheme); }

    document.body.appendChild(stage);

    try {
      taskBoxesAsPictures(stage);

      var elements = stage.querySelectorAll('*');

      for (var i = 0; i < elements.length; i++) {
        applyInlineStyle(elements[i]);
      }

      taskListsAsParagraphs(stage);

      return stage.innerHTML;
    } catch (err) {
      report('warning', 'Could not inline styles for the clipboard: ' + err.message, err.stack);

      // Better to hand over markup that leans on the stylesheet than nothing at all.
      return source.innerHTML;
    } finally {
      document.body.removeChild(stage);

      if (theme === null) { root.removeAttribute('data-theme'); }
      else { root.setAttribute('data-theme', theme); }

      applyColorTheme();
    }
  }

  /*
    A task item's box, for the clipboard, as the picture the Word export draws.

    The preview's box is an <input type="checkbox">, and pasted HTML has no checkbox: Word drops
    the element, so a task arrived as an ordinary bullet with nothing to say it was a task. No
    character looks like the preview's box either - see TaskBoxPicture.cs - so the box goes as
    a placeholder picture carrying what the box looked like here: ticked or not, its color, and
    its size. The packager draws the PNG from those (TaskBoxPictures.cs), with the same code the
    Word export uses, so a paste and an export of one list agree and the box is drawn in one
    place only.

    The color is read from the box as the stylesheet drew it, which by now is the light palette
    in the export theme, so nothing here names a color.
  */
  function taskBoxesAsPictures(stage) {
    var boxes = stage.querySelectorAll('.task-list-item input[type="checkbox"]');

    for (var i = 0; i < boxes.length; i++) {
      var box = boxes[i];
      var ticked = box.checked || box.hasAttribute('checked');
      var style = getComputedStyle(box);
      var picture = document.createElement('img');
      var size = Math.round(parseFloat(style.width)) || 16;

      picture.setAttribute('data-mq-task-box', ticked ? 'ticked' : 'open');
      picture.setAttribute('data-mq-task-color', hexOf(ticked ? style.backgroundColor : style.borderTopColor));
      picture.setAttribute('width', String(size));
      picture.setAttribute('height', String(size));
      picture.setAttribute('alt', ticked ? 'Done' : 'Not done');

      box.parentNode.replaceChild(picture, box);

      // The space after the box is written by the packager, in the markup Word keeps (see
      // TaskBoxPictures.cs). The one the item's text starts with goes, or a reader other than
      // Word would show two.
      var next = picture.nextSibling;
      if (next && next.nodeType === 3) { next.nodeValue = next.nodeValue.replace(/^\s+/, ''); }
    }
  }

  // rgb(r, g, b) as #rrggbb, which is what the packager reads.
  function hexOf(value) {
    var parts = /(\d+)\D+(\d+)\D+(\d+)/.exec(value || '');
    if (!parts) { return ''; }

    return '#' + [parts[1], parts[2], parts[3]].map(function (n) {
      return ('0' + Number(n).toString(16)).slice(-2);
    }).join('');
  }

  /*
    A list holding tasks, written for the clipboard as paragraphs rather than as a list.

    Word cannot put a box on one item of a list and a bullet on the next: a list's marker is
    defined per level, not per item, and pasted HTML has no way to say "no bullet here" that
    Word honors - list-style-type: none on the item was tried and ignored. The Word export meets
    the same wall and answers it by writing a task item as an ordinary paragraph with its box
    hung where a bullet would be (ApplyListFormatting in BlockRenderer.cs).

    The copy goes one step further and writes the plain items the same way, with a bullet
    character, so the two kinds sit on one edge: flush with the table and the paragraphs around
    them at the top level, as in the preview, and 1.6em further in for each level of nesting.
    A hanging indent keeps a wrapped line under the text rather than under the marker. A list
    with no tasks in it is not touched and pastes as a real Word list.

    Runs after the styles are inlined, so what is moved already carries its own colors and
    fonts. Only the list's outermost task lists are taken; nested ones are reached from there.
  */
  var TASK_INDENT_EM = 1.6;

  function taskListsAsParagraphs(stage) {
    var lists = stage.querySelectorAll('ul.contains-task-list');

    for (var i = 0; i < lists.length; i++) {
      var list = lists[i];

      if (!list.parentNode || (list.parentElement && list.parentElement.closest('ul.contains-task-list'))) {
        continue;
      }

      var blocks = taskListBlocks(list, 0);
      var parent = list.parentNode;

      for (var j = 0; j < blocks.length; j++) {
        parent.insertBefore(blocks[j], list);
      }

      if (blocks.length) {
        blocks[blocks.length - 1].style.marginBottom = list.style.marginBottom || '0';
      }

      parent.removeChild(list);
    }
  }

  function taskListBlocks(list, level) {
    var blocks = [];
    var items = list.children;

    for (var i = 0; i < items.length; i++) {
      var item = items[i];

      if (item.tagName !== 'LI') { continue; }

      var lead = document.createElement('p');
      lead.style.marginTop = '0';
      lead.style.marginBottom = item.style.marginBottom || '0';
      lead.style.marginLeft = ((level + 1) * TASK_INDENT_EM) + 'em';
      lead.style.textIndent = '-' + TASK_INDENT_EM + 'em';

      // A task's box is already there, as a picture, from taskBoxesAsPictures.
      if (!item.classList.contains('task-list-item')) {
        lead.appendChild(document.createTextNode('\u2022 '));
      }

      blocks.push(lead);

      var nodes = Array.prototype.slice.call(item.childNodes);

      for (var k = 0; k < nodes.length; k++) {
        var node = nodes[k];
        var block = node.nodeType === 1 && /^(P|UL|OL|PRE|BLOCKQUOTE|DIV|TABLE|H[1-6])$/.test(node.tagName);

        if (!block) {
          lead.appendChild(node);
        } else if (node.tagName === 'P' && lead === blocks[blocks.length - 1] && !hasItemText(lead)) {
          // A loose list puts an item's first text in a paragraph of its own; it is the lead.
          while (node.firstChild) { lead.appendChild(node.firstChild); }
        } else if (node.tagName === 'UL' && node.classList.contains('contains-task-list')) {
          blocks.push.apply(blocks, taskListBlocks(node, level + 1));
        } else {
          node.style.marginLeft = ((level + 1) * TASK_INDENT_EM) + 'em';
          blocks.push(node);
        }
      }
    }

    return blocks;
  }

  // Whether the lead paragraph holds anything beyond the marker it was given.
  function hasItemText(lead) {
    return lead.textContent.replace(/•/g, '').trim().length > 0;
  }

  /*
    Flattens a translucent color onto white.

    Word's HTML parser is old enough to predate rgba(), and drops a declaration it cannot
    read rather than approximating it -- so every tinted callout background would simply
    vanish. Compositing here against the white the fragment is pinned to gives the same
    color in a form anything can read.
  */
  function opaque(value) {
    var parts = /^rgba\(\s*([\d.]+)\s*,\s*([\d.]+)\s*,\s*([\d.]+)\s*,\s*([\d.]+)\s*\)$/.exec(value);
    if (!parts) { return value; }

    var alpha = parseFloat(parts[4]);
    if (alpha >= 1) { return 'rgb(' + parts[1] + ', ' + parts[2] + ', ' + parts[3] + ')'; }

    function blend(channel) {
      return Math.round(parseFloat(channel) * alpha + 255 * (1 - alpha));
    }

    return 'rgb(' + blend(parts[1]) + ', ' + blend(parts[2]) + ', ' + blend(parts[3]) + ')';
  }

  function applyInlineStyle(element) {
    // SVG carries its own presentation attributes and its style property behaves
    // differently; mermaid diagrams already arrive self-describing.
    //
    // MathML is skipped for a different reason. Word will turn it into a real equation, but
    // only while it still looks like MathML: a style attribute on every mrow and mi is enough
    // for it to give up and paste the characters instead. Nothing in the whitelist below would
    // have improved an equation in any case - MathML does its own layout.
    if (element.namespaceURI
        && (element.namespaceURI.indexOf('svg') >= 0 || element.namespaceURI.indexOf('MathML') >= 0)) {
      return;
    }

    var computed = window.getComputedStyle(element);
    var parent = element.parentElement ? window.getComputedStyle(element.parentElement) : null;
    var declarations = [];

    for (var i = 0; i < INLINE_STYLE_PROPERTIES.length; i++) {
      var name = INLINE_STYLE_PROPERTIES[i];
      var value = computed.getPropertyValue(name);

      if (!value) { continue; }

      if (INHERITED_PROPERTIES[name]) {
        if (parent && parent.getPropertyValue(name) === value) { continue; }
      } else if (EMPTY_VALUES[value]) {
        continue;
      }

      declarations.push(name + ':' + opaque(value));
    }

    if (declarations.length) {
      var existing = element.getAttribute('style');
      element.setAttribute('style', existing ? existing + ';' + declarations.join(';') : declarations.join(';'));
    }
  }

  /*
    The Find family: find, replace, find next, find previous and go to line.

    Held apart from the rest of the Edit menu because each of them puts something on screen
    that the user then works in - a widget, or a selection they have to be able to see. Two
    things follow from that, and neither applies to undo or select-all:

      - the source pane has to be laid out before the command runs, not merely asked for.
        A widget opened on a pane that is still display:none opens nowhere, and Monaco's
        focus() on a hidden editor does nothing at all;

      - nothing may take the keyboard back afterwards. The ordinary showSource switches view
        with takeFocus, which lands a focusPane in the editor a moment later and pulls the
        caret straight back out of the search box.

    So this posts showSourceForFind, whose host side switches to split without taking focus,
    parks the command, and lets setViewMode run it once the pane has a size.
  */
  var FIND_COMMANDS = {
    find: true,
    replace: true,
    findNext: true,
    findPrevious: true,
    gotoLine: true
  };

  function runFindCommand(command, seed) {
    if (!state.editor) { return; }

    if (state.viewMode === 'Preview') {
      state.pendingFind = { command: command, seed: seed || '' };
      post('command', { name: 'showSourceForFind' });
      return;
    }

    applyFindCommand(command, seed);
  }

  function applyFindCommand(command, seed) {
    var editor = state.editor;
    if (!editor) { return; }

    // A find parked for a view mode change runs from inside setViewMode, a frame before that
    // switch would place the panes. Revealing a match is a place the user asked for, so it is
    // the placement that gives way rather than the match. See cancelModeSwitch.
    cancelModeSwitch();

    // In split view the preview may be holding the keyboard, which is the other half of why
    // these arrive here at all: an editor answers a keystroke only while it has focus.
    editor.focus();

    var actionId = EDITOR_ACTIONS[command];
    var action = actionId ? editor.getAction(actionId) : null;

    if (!action) {
      report('warning', 'Editor action is unavailable: ' + (actionId || command));
      return;
    }

    var done = action.run();

    if (!seed) { return; }

    if (done && typeof done.then === 'function') {
      done.then(function () { seedFindTerm(seed); });
    } else {
      seedFindTerm(seed);
    }
  }

  /*
    Puts a term in the find box, over whatever the action seeded from the editor's own
    selection - which, for a search started from the preview, is wherever the caret was left
    rather than what the user is looking at.

    Set after the action has run rather than before, because the action seeds the box itself
    as it opens and would overwrite anything written first.
  */
  function seedFindTerm(term) {
    var editor = state.editor;
    if (!editor) { return; }

    try {
      var controller = editor.getContribution('editor.contrib.findController');

      if (controller && typeof controller.setSearchString === 'function') {
        controller.setSearchString(term);
      }
    } catch (err) {
      report('warning', 'Could not seed the find box', err && err.message);
    }
  }

  /*
    What is selected in the preview, when it is worth searching for.

    Ctrl+Shift+F seeds Find All from the editor's selection; this is the preview's half of
    the same idea. A search started from the rendered text should look for the words the
    user has their eye on, not for whatever the source pane was last left on.

    Single line only, matching SelectedTermAsync in the view model - a selection spanning
    lines is not a search term. Rendered text is not always source text either, so a term
    that crosses markup finds nothing; the box is then open with the term in it, which is a
    better place to correct it from than an empty one.
  */
  function previewSelectionTerm() {
    var dom = window.getSelection();

    if (!dom || dom.isCollapsed || dom.rangeCount === 0) { return ''; }
    if (!els.preview.contains(dom.anchorNode) || !els.preview.contains(dom.focusNode)) { return ''; }

    var text = String(dom).trim();

    return (text && text.indexOf('\n') < 0) ? text : '';
  }

  // Only the two that open a search box are seeded. Go to line has nothing to seed, and
  // stepping a search is meant to repeat the term already in the box.
  function findSeedFor(command) {
    return (command === 'find' || command === 'replace') ? previewSelectionTerm() : '';
  }

  function hasPreviewSelection() {
    var dom = window.getSelection();

    return !!dom && !dom.isCollapsed && dom.rangeCount > 0
      && els.preview.contains(dom.getRangeAt(0).commonAncestorContainer);
  }

  /// Everything in the preview and nothing outside it. The preview's right-click menu, and Ctrl+A.
  function selectAllInPreview() {
    var range = document.createRange();
    range.selectNodeContents(els.preview);

    var dom = window.getSelection();
    if (!dom) { return; }

    dom.removeAllRanges();
    dom.addRange(range);

    // Otherwise the next keystroke goes wherever focus happened to be, and the
    // selection the user just asked for is dropped without being used.
    els.preview.focus({ preventScroll: true });
  }

  function runEditorCommand(command) {
    var editor = state.editor;
    if (!editor) { return; }

    // The Find family has its own route, so a command picked from the menu and the same one
    // typed as a shortcut arrive at the widget on identical terms.
    if (FIND_COMMANDS[command]) {
      runFindCommand(command, findSeedFor(command));
      return;
    }

    // These commands act on the source pane, so bring it into view first; otherwise the
    // edit would land on a pane the user cannot see.
    if (state.viewMode === 'Preview') {
      post('command', { name: 'showSource' });
    }

    editor.focus();

    if (command === 'selectAll') {
      var model = editor.getModel();
      if (model) { editor.setSelection(model.getFullModelRange()); }
      return;
    }

    var actionId = EDITOR_ACTIONS[command];
    if (!actionId) {
      report('warning', 'Unknown edit command: ' + command);
      return;
    }

    // undo and redo are editor triggers rather than registered actions.
    if (command === 'undo' || command === 'redo') {
      editor.trigger('menu', actionId, null);
      return;
    }

    var action = editor.getAction(actionId);

    if (action) {
      action.run();
    } else {
      report('warning', 'Editor action is unavailable: ' + actionId);
    }
  }

  // ------------------------------------------------------------------- tabs

  /*
    Each tab owns a Monaco text model. Switching tabs swaps the model on the single editor
    and restores the view state captured when the tab was last left, so undo history,
    selection and scroll position all survive. Creating models is cheap; re-tokenizing a
    large document on every switch would not be.
  */

  function openTab(id, text, html) {
    if (!state.monaco || state.tabs[id]) { return; }

    var tab = state.tabs[id] = {
      model: state.monaco.editor.createModel(text, 'markdown'),
      viewState: null,
      html: html,
      previewScrollTop: 0,
      // Whether the source is split for this tab, where the bar is and which half is active.
      // See the "split source" section; made by splitOf on first use.
      split: null,

      // Decoration ids for this tab's misspellings. See setSpelling.
      spellInk: [],

      // Decoration ids for this tab's dead links, and the findings they were drawn from, held
      // in step by index. See setLinkFindings: the decoration knows where the reference is now,
      // the finding knows what is wrong with it, and neither can answer on its own.
      linkInk: [],
      linkFindings: [],

      // Files a relative reference in this document could point at, pushed by the host because
      // the page cannot read a disk. See setLinkTargets.
      linkTargets: [],

      // Whether this document takes typing. Per tab because one editor serves all of them;
      // the host sets it and activateTab puts it back on. See setReadOnly.
      readOnly: false,

      // A reviewer's comments, when this document is under review: { active, comments }. Per
      // tab so a tab switch redraws the right ones. See setReview.
      review: null,

      /*
        Bookmarks, as this document's text now places them: [{ id, line, text, length, moved }]
        in the order they were made. The snapshot is what the tracker reasons from, and
        bookmarkInk only draws it. See the bookmarks section.
      */
      bookmarks: [],
      bookmarkInk: [],

      // Raised by every whole-document replacement and every setBookmarks; a report carries it,
      // so the host can refuse one that describes text a Format has since replaced.
      bookmarkGeneration: 0,

      // The report waiting out its delay, and the generation of a replacement whose relocated
      // bookmarks the host has not sent back yet (null when none is).
      bookmarkTimer: 0,
      bookmarkAwaiting: null,
      bookmarkTextBefore: '',
      bookmarkReplacing: false,

      // Snapshots by alternative version id, for undo and redo, and the version last seen.
      bookmarkVersions: [],
      bookmarkSeenVersion: 0
    };

    tab.bookmarkSeenVersion = tab.model.getAlternativeVersionId();
    tab.model.onDidChangeContent(function (e) { trackBookmarks(id, e); });
  }

  /*
    The color theme the diagrams on the page were last drawn in, and the pending redraw.

    A theme change redraws diagrams only when the theme they show is not the one in force,
    which is what lets a gallery preview that is abandoned before the pointer rests cost
    nothing at all: the timer is canceled, the theme goes back, and the two still agree.
    The cache is keyed by the themed definition, so a theme already seen redraws from it.
  */
  var DIAGRAM_PREVIEW_REST = 300;
  var diagramTheme = null;
  var diagramTimer = 0;

  function scheduleDiagramRedraw(delay) {
    clearTimeout(diagramTimer);

    diagramTimer = setTimeout(function () {
      diagramTimer = 0;

      if (diagramTheme === state.colorTheme) { return; }

      diagramTheme = state.colorTheme;

      if (els.preview.querySelector('pre.mermaid')) { redrawDiagrams(); }
    }, delay);
  }

  /*
    Draws every diagram on the page again, in place. For a change that alters how a diagram is
    drawn rather than what it says: light and dark, the color theme, the export theme.

    In place is the point. This used to put the tab's HTML back and let the render pass draw
    everything from scratch, which turned each diagram back into its definition text for a
    moment - a different height - so the page grew and shrank under a reader who had not moved,
    and the scroll bar walked up and back down with it. Now each diagram keeps its drawing until
    the new one is ready and the two simply swap; a theme changes colors, not sizes, so nothing
    around it moves.

    One at a time, like the render pass: mermaid keeps a single working area per document. A
    block still waiting for its first drawing is left to the pass that is drawing it, which reads
    the theme in force when it gets there.
  */
  function redrawDiagrams() {
    var blocks = Array.prototype.filter.call(
      els.preview.querySelectorAll('pre.mermaid[data-processed]'),
      function (block) { return diagramSources.has(block); });

    if (blocks.length === 0) { return; }

    ensureMermaid().then(function (mermaid) {
      var chain = Promise.resolve();

      blocks.forEach(function (block) {
        chain = chain.then(function () {
          // A block an edit has replaced in the meantime is no longer on the page to redraw.
          if (!block.isConnected) { return null; }

          return renderOneDiagram(mermaid, block, false, diagramSources.get(block));
        });
      });

      return chain;
    }).then(function () {
      // A pop-out following one of these is owed its new drawing.
      reportDiagrams();
    }).catch(function (err) {
      report('warning', 'Diagrams could not be redrawn', err && err.message);
    });
  }

  /*
    Puts the color theme in force. An id the page does not know - which the host does not send,
    but a page is not the place to trust that - leaves the theme already showing alone.
    Asking for the theme already showing costs nothing; see color-theme.js.
  */
  function applyColorTheme() {
    var theme = state.colorThemes[state.colorTheme];

    if (theme) {
      window.mqColorTheme.apply(
        theme,
        state.colorThemes[state.exportColorTheme],
        state.colorThemesRevision + '|' + state.colorTheme + '|' + state.exportColorTheme);
    }
  }

  /// Everything about the themes in force that a diagram is drawn from, to compare before and after.
  function diagramColorsInForce() {
    function colors(id) {
      var theme = state.colorThemes[id];

      if (!theme) { return null; }

      return ['light', 'dark'].map(function (mode) {
        return Object.keys(theme[mode])
          .filter(function (slot) { return slot.indexOf('diagram-') === 0; })
          .map(function (slot) { return slot + theme[mode][slot]; });
      });
    }

    return JSON.stringify([state.colorTheme, state.exportColorTheme, colors(state.colorTheme), colors(state.exportColorTheme)]);
  }

  /// True when what leaves the app cannot be the drawing on screen: the screen is dark, or
  /// exports are drawn in a theme of their own.
  function needsOutputCopy() {
    return mermaidTheme() === 'dark' || state.exportColorTheme !== state.colorTheme;
  }

  /*
    Puts the read-only option on the editor.

    Its own function because two places need it and they must not drift: the handler, for the
    tab already on screen, and activateTab, for one arriving. Both go through here so there is
    one answer to what read-only does to the editor.
  */
  /*
    What the editor says when somebody types into a read-only document.

    Monaco's own wording is "Cannot edit in read-only editor", which is the wrong voice twice
    over: Marqora does not call itself "the editor" when talking to the reader, and the sentence
    explains the mechanism rather than the document. Short on purpose - this appears every time a
    key is pressed, so it is read once and then bumped into repeatedly.

    An IMarkdownString rather than a plain string, which is the shape the option takes.
  */
  var READ_ONLY_MESSAGE = { value: 'This document is read-only' };

  // The same refusal while a review holds the document, said the way the rest of the app says it:
  // the reader did not mark this document, and "read-only" would send them looking for a mark.
  var REVIEW_MESSAGE = { value: 'Commenting — the text is locked until the review ends' };

  function applyReadOnly(readOnly, reviewing) {
    if (!state.editor) { return; }

    // Both halves: they show one document, and only one of them having the lock would be a way
    // round it.
    setEditorOptions({
      readOnly: readOnly,
      domReadOnly: readOnly,
      readOnlyMessage: reviewing ? REVIEW_MESSAGE : READ_ONLY_MESSAGE
    });
  }

  function applyTabReadOnly(tab) {
    applyReadOnly(tab.readOnly, !!(tab.review && tab.review.active));
  }

  function activateTab(id, documentPath) {
    var tab = state.tabs[id];

    // Being asked for a tab that was never opened means the host sent activate before open.
    // That used to fail silently and leave a blank window, so it is reported rather than
    // swallowed.
    if (!tab) {
      report('warning', 'Asked to activate an unknown tab', String(id));
      return;
    }

    if (!state.editor) { return; }

    if (state.activeTabId === id) {
      /*
        The tab already showing, asked for again. Redrawn only when it has moved: a Save As
        into another folder changes where its relative pictures come from, and the preview
        has to fetch them again.

        Otherwise nothing. At startup the restored session's activate is queued until the
        page is ready, and the ready handler then pushes every tab again for a page rebuilt
        after a crash - so the tab in front was asked for twice, and the second rebuilt the
        preview while the first was still drawing its diagrams, drawing every one twice.
      */
      if (documentPath === state.activeTabPath && state.lastHtml === tab.html) { return; }

      state.activeTabPath = documentPath;
      state.lastHtml = null;
      applyPreviewHtml(tab.html, false);
      return;
    }

    rememberActiveTab();

    state.activeTabId = id;
    state.activeTabPath = documentPath;

    /*
      The incoming tab's split, before its model goes on: which half is active decides what
      state.editor is, and everything below reads state.editor. A split tab gets the bottom
      editor back with its own model; an unsplit one leaves the bottom editor holding nothing, so
      a hidden half never keeps an old document alive or answers its events.
    */
    var split = splitOf(tab);
    var bottom = split.open ? ensureBottomEditor() : state.editors.bottom;
    if (split.open && !bottom) { split.open = false; }

    state.editor = split.open && split.activeHalf === 'bottom' ? bottom : state.editors.top;
    state.activeHalf = halfOf(state.editor);

    state.suppressEditorEvents = true;
    state.editors.top.setModel(tab.model);
    if (bottom) { bottom.setModel(split.open ? tab.model : null); }
    state.suppressEditorEvents = false;

    // Before the view state is restored, so the incoming document's answer is on the editor
    // from the first frame. The option lives on the editor and the answer lives on the tab, so
    // without this an ordinary document would inherit whatever the last marked one left behind.
    applyTabReadOnly(tab);

    applySplitLayout();

    // Each half's own place, after the layout, so a scroll is put back against the half's height.
    if (tab.viewState && tab.viewState.top) {
      state.editors.top.restoreViewState(tab.viewState.top);
    }

    if (split.open && tab.viewState && tab.viewState.bottom) {
      bottom.restoreViewState(tab.viewState.bottom);
    }

    // The tab's own selection is back, and the theme may have changed while it was away.
    paintSelectionForeground();

    // Force a redraw even when the HTML matches the outgoing tab's.
    state.lastHtml = null;
    applyPreviewHtml(tab.html, false, tab.previewTopLine || 0);

    // Where this tab was, not where the last one was. A placement still settling from a view
    // mode change was read off the document being left, and has nothing to say about this one.
    cancelModeSwitch();
    els.previewPane.scrollTop = tab.previewScrollTop || 0;

    // The WebView is collapsed by the host until a document exists, so the page may have
    // laid out at zero size. Monaco caches its dimensions and renders nothing when those
    // are stale, so it is told to re-measure every time a tab is brought up.
    layoutEditors();
    if (split.open) { clampSourceSplit(); }

    updateWrapGlyphs();
    emitStats();
    emitCaretState();
    reportSourceSplitIfChanged();
    reportLayout('activateTab');
    announceFirstDocumentShown();
  }

  /*
    Tells the host, once, that the first document is on screen - two frames after its tab was
    brought up, the first for layout and the second for the paint that follows it. The host
    keeps "Opening your documents…" up until then: the document becomes the active one about a
    second before the preview has drawn it, and taking the message down at activation left that
    second as a blank window.
  */
  function announceFirstDocumentShown() {
    if (state.firstDocumentShown) { return; }

    state.firstDocumentShown = true;

    requestAnimationFrame(function () {
      requestAnimationFrame(function () {
        post('firstDocumentShown', {});
      });
    });
  }

  /// Captures the outgoing tab's cursor, scroll and preview position.
  function rememberActiveTab() {
    var current = state.activeTabId ? state.tabs[state.activeTabId] : null;
    if (!current || !state.editor) { return; }

    // Each half's place, by half: the top editor always, the bottom one while it shows this tab.
    var bottom = state.editors.bottom;

    current.viewState = {
      top: state.editors.top.saveViewState(),
      bottom: bottom && bottom.getModel() === current.model ? bottom.saveViewState() : null
    };

    current.previewScrollTop = els.previewPane.scrollTop;

    // As a line as well as a distance: the distance is good for the first frame, while the
    // incoming HTML still has its diagrams and math to draw, and the line is what the render
    // goes back to once they are in. A preview hidden by source view measures nothing, so
    // the line from when it last showed is kept.
    if (els.previewPane.clientHeight > 0) {
      current.previewTopLine = previewTopLine();
    }
  }

  function closeTab(id) {
    var tab = state.tabs[id];
    if (!tab) { return; }

    // A report still waiting out its delay goes now; afterwards there is no model to read.
    if (tab.bookmarkTimer) { reportBookmarks(id); }
    if (state.bookmarkArrival && state.bookmarkArrival.tabId === id) { state.bookmarkArrival = null; }

    // A model still attached to an editor must be detached before disposal. Either editor: a
    // hidden bottom half can still hold an older tab's model.
    if (state.activeTabId === id) {
      state.activeTabId = null;
    }

    forEachEditor(function (editor) {
      if (editor.getModel() === tab.model) { editor.setModel(null); }
    });

    tab.model.dispose();
    delete state.tabs[id];
  }

  /// Blanks the surface when the last tab closes, so no stale document lingers behind.
  function clearSurface() {
    rememberActiveTab();

    state.activeTabId = null;
    state.lastHtml = null;

    forEachEditor(function (editor) { editor.setModel(null); });
    state.editor = state.editors.top;
    state.activeHalf = 'top';
    reportedSplit = null;

    if (state.editors.top) { applySplitLayout(); }

    els.preview.innerHTML = '';
    els.previewPane.scrollTop = 0;
    state.lineMapDirty = true;
    updateWrapGlyphs();
    scheduleBookmarkRail();
  }

  /*
    Squiggles, by owner.

    Monaco keeps markers per model and per owner string, and setModelMarkers replaces an
    owner's whole set rather than adding to it. Document problems and spelling are switched
    on and off independently, so they own separate names: publishing one under the other's
    name would silently wipe it.

    Markers hang off the model rather than the editor, so a tab that is not on screen can be
    marked up without being brought forward, exactly as updatePreview already updates its HTML.
  */
  function setMarkers(id, owner, markers) {
    var tab = state.tabs[id];
    if (!tab || !tab.model || !state.monaco) { return; }

    state.monaco.editor.setModelMarkers(tab.model, owner, markers || []);
  }

  function clearMarkers(owner) {
    if (!state.monaco) { return; }

    for (var id in state.tabs) {
      if (Object.prototype.hasOwnProperty.call(state.tabs, id) && state.tabs[id].model) {
        state.monaco.editor.setModelMarkers(state.tabs[id].model, owner, []);
      }
    }
  }

  // ---------------------------------------------------------------- inbound

  /*
    Names the open file in the page title.

    Nothing of it reaches the printed page, which carries the document and nothing else. The
    title is set because it is what the print queue lists the job under, and what Chromium
    writes into a PDF's Title property. The file's name, never its path: the path went into
    every PDF, and so to whoever it was sent. A print or a PDF names the document properly -
    its front matter's title, as Word does - through prepareForPrint.
  */
  function setPrintSource(path) {
    var name = path ? path.replace(/^.*[\\/]/, '') : '';

    document.title = name || 'Marqora';
  }

  /*
    The rendered diagram carrying a given definition, or null.

    Walked rather than selected: the hash goes in an attribute selector as a literal, and
    what mermaid hashes with is not something to assume is safe to put in one.
  */
  function diagramByHash(hash) {
    if (!hash) { return null; }

    var blocks = els.preview.querySelectorAll('pre.mermaid[data-mq-diagram]');

    for (var i = 0; i < blocks.length; i++) {
      if (blocks[i].getAttribute('data-mq-diagram') === hash) { return blocks[i]; }
    }

    return null;
  }

  // -------------------------------------------------------------- bookmarks

  /*
    Bookmarks.

    The host keeps the record, which outlives the tab and the session; this side knows where each
    bookmark is now. Each tab holds a snapshot, [{ id, line, text, length, moved }] in the order
    the bookmarks were made, and the snapshot is the truth: the decorations only draw it.

    Monaco has no "before change" hook, and by the time a change event arrives a decoration over a
    rewritten line may already have collapsed somewhere else. So the tracker reasons from the
    snapshot and the event's list of changes, never from where a decoration ended up, and draws
    the decorations again from what it decided.

    A whole-document replacement (Format, Replace All, a reload) is not tracked here at all. It is
    one change over everything, and only the host has both texts to diff: the bookmarks are hidden,
    the host is told (bookmarksDisplaced), and it sends back where they belong (setBookmarks).
  */
  var BOOKMARK_TEXT_LIMIT = 200; // Bookmark.TextLimit: longer lines are matched by how they start.
  var BOOKMARK_REPORT_DELAY = 300;
  var BOOKMARK_VERSIONS_KEPT = 20;

  // A registered overview-ruler color nothing in this editor draws with: the merge-conflict
  // ruler, which the standalone editor never shows. defineThemes points it at the accent, and
  // Monaco looks it up again on every setTheme, so the tick follows the theme without a redraw.
  var BOOKMARK_TICK_COLOR = 'editorOverviewRuler.commonContentForeground';

  var bookmarkSequence = 0;

  /*
    Lines are one-based in the editor and zero-based, and fractional, in the preview's line map.
    These two are the only places the difference is spelled out.
  */
  function previewLineToSource(line) { return Math.floor(line) + 1; }
  function sourceLineToPreview(line) { return line - 1; }

  /// The same test as Bookmark.Matches on the host: text cut at the limit matches how a line starts.
  function bookmarkMatches(line, stored) {
    return stored.length >= BOOKMARK_TEXT_LIMIT ? line.indexOf(stored) === 0 : line === stored;
  }

  function collapseWhitespace(text) { return text.trim().replace(/\s+/g, ' '); }

  function newBookmarkId() {
    bookmarkSequence += 1;
    return Date.now().toString(36) + '-' + bookmarkSequence.toString(36);
  }

  function copyBookmarks(marks) {
    return marks.map(function (mark) {
      return { id: mark.id, line: mark.line, text: mark.text, length: mark.length, moved: !!mark.moved };
    });
  }

  /// Reads every bookmark's line again, clamped to the document: its text, cut, and its full length.
  function refreshBookmarkText(tab) {
    var model = tab.model;
    var count = model.getLineCount();

    tab.bookmarks.forEach(function (mark) {
      mark.line = clamp(mark.line, 1, count);

      var text = model.getLineContent(mark.line);
      mark.text = text.length > BOOKMARK_TEXT_LIMIT ? text.slice(0, BOOKMARK_TEXT_LIMIT) : text;
      mark.length = text.length;
    });
  }

  /*
    Never two bookmarks on one line. The one made first keeps it; the others are handed back as
    dropped, for the caller to record so that undo can bring them back. Lines are clamped first.
  */
  function settleBookmarks(marks, lineCount) {
    var taken = {};
    var kept = [];
    var dropped = [];

    marks.forEach(function (mark) {
      mark.line = clamp(mark.line, 1, lineCount);

      if (taken[mark.line]) { dropped.push(mark); return; }

      taken[mark.line] = true;
      kept.push(mark);
    });

    return { kept: kept, dropped: dropped };
  }

  /// Draws a tab's bookmarks in the gutter and the overview ruler, and on the preview's rail.
  function drawBookmarks(id) {
    inkBookmarks(state.tabs[id]);
    if (id === state.activeTabId) { scheduleBookmarkRail(); }
  }

  function inkBookmarks(tab) {
    if (!tab || !state.monaco || tab.model.isDisposed()) { return; }

    var monaco = state.monaco;

    // Hidden while a replacement's relocation is on its way: they would sit wherever the edit
    // collapsed them, which is nowhere in particular.
    var marks = tab.bookmarkAwaiting === null ? tab.bookmarks : [];

    tab.bookmarkInk = tab.model.deltaDecorations(tab.bookmarkInk, marks.map(function (mark) {
      return {
        // Zero-width at the line's start: it marks a line, not the text on it (D5).
        range: new monaco.Range(mark.line, 1, mark.line, 1),
        options: {
          isWholeLine: true,
          stickiness: monaco.editor.TrackedRangeStickiness.NeverGrowsWhenTypingAtEdges,
          glyphMarginClassName: 'mq-bookmark',
          overviewRuler: { color: { id: BOOKMARK_TICK_COLOR }, position: monaco.editor.OverviewRulerLane.Full }
        }
      };
    }));
  }

  // ---- reports

  function cancelBookmarkReport(tab) {
    if (tab.bookmarkTimer) {
      clearTimeout(tab.bookmarkTimer);
      tab.bookmarkTimer = 0;
    }
  }

  function bookmarkMarksPayload(marks) {
    return marks.map(function (mark) {
      return { id: mark.id, line: mark.line, text: mark.text, moved: !!mark.moved };
    });
  }

  /// Tells the host where this tab's bookmarks are now. extra rides along: a toggle says what it did.
  function reportBookmarks(id, extra) {
    var tab = state.tabs[id];
    if (!tab) { return; }

    cancelBookmarkReport(tab);

    var payload = {
      documentId: id,
      generation: tab.bookmarkGeneration,
      marks: bookmarkMarksPayload(tab.bookmarks)
    };

    if (extra) {
      Object.keys(extra).forEach(function (key) { payload[key] = extra[key]; });
    }

    post('bookmarksChanged', payload);
  }

  /// The tab is captured now, never read from activeTabId when the timer fires.
  function scheduleBookmarkReport(id) {
    var tab = state.tabs[id];
    if (!tab) { return; }

    cancelBookmarkReport(tab);

    tab.bookmarkTimer = setTimeout(function () {
      tab.bookmarkTimer = 0;
      if (state.tabs[id] === tab) { reportBookmarks(id); }
    }, BOOKMARK_REPORT_DELAY);
  }

  // ---- the version map (D4.3)

  function rememberBookmarkVersion(tab, version, marks) {
    tab.bookmarkVersions = tab.bookmarkVersions.filter(function (entry) { return entry.version !== version; });
    tab.bookmarkVersions.push({ version: version, marks: copyBookmarks(marks) });

    while (tab.bookmarkVersions.length > BOOKMARK_VERSIONS_KEPT) { tab.bookmarkVersions.shift(); }
  }

  function bookmarkVersion(tab, version) {
    for (var i = 0; i < tab.bookmarkVersions.length; i++) {
      if (tab.bookmarkVersions[i].version === version) { return tab.bookmarkVersions[i]; }
    }

    return null;
  }

  /*
    Takes bookmarks that no longer exist out of every kept snapshot, so that undo cannot bring
    back one that was removed on purpose. A bookmark made since a snapshot was kept is not in it,
    and is not lost by restoring it either: see trackBookmarks.
  */
  function forgetBookmarkIds(tab, keep) {
    tab.bookmarkVersions.forEach(function (entry) {
      entry.marks = entry.marks.filter(function (mark) { return keep(mark.id); });
    });
  }

  // ---- the tracker (D5)

  /*
    Within a change that spans lines, the inserted line that still says what the bookmarked line
    said: exactly first, then once whitespace is collapsed, the nearest to where it was, and never
    a line another bookmark in the same change has claimed. -1 when none does.

    This is what carries a bookmark through Alt+Up and Alt+Down, a paste over a block that kept a
    line, and the undo of a replacement the version map no longer holds. A blank line is never
    found this way: blank lines are everywhere, and one is only itself in place.
  */
  function findInChange(parts, startColumn, mark, expected, claimed) {
    if (mark.text === '') { return -1; }

    var last = parts.length - 1;
    var from = clamp(expected, 0, last);
    var collapsed = mark.text.length < BOOKMARK_TEXT_LIMIT ? collapseWhitespace(mark.text) : null;

    function whole(j) { return (j > 0 || startColumn === 1) && !claimed[j]; }

    for (var pass = 0; pass < (collapsed === null ? 1 : 2); pass++) {
      for (var d = 0; d <= last; d++) {
        // The later line first on a tie, as BookmarkRelocator settles it on the host.
        var candidates = d === 0 ? [from] : [from + d, from - d];

        for (var c = 0; c < candidates.length; c++) {
          var j = candidates[c];
          if (j < 0 || j > last || !whole(j)) { continue; }

          var found = pass === 0
            ? bookmarkMatches(parts[j], mark.text)
            : collapseWhitespace(parts[j]) === collapsed;

          if (found) { return j; }
        }
      }
    }

    return -1;
  }

  /*
    Where each bookmark's line went, for one content change event: [{ line } or null for gone].

    Monaco lists an event's changes from the end of the document to the start, each in the
    coordinates from before the event, so applying them in order never moves a range not yet
    applied. For each change:

    - A bookmark above it is untouched, and one below it shifts by the lines it added or took.
    - On a line the change stays within, the bookmark stays - typing, a whole-line rewrite, Enter
      in the middle or at the end - except that text inserted at the very start of the line
      pushes the line's own text down, and the bookmark goes with it.
    - Inside a change that spans lines, the line is first looked for among the inserted lines
      (findInChange). Failing that, a block replaced by as many lines or more keeps its bookmarks
      line for line, as a heading or list toggle across a selection does. Otherwise a line is
      gone only when all of it was inside the range: from before its start to its end, or from
      its start onto a later line when fewer line breaks went in than came out. That is
      Ctrl+Shift+K, a cut of whole lines, and a selection across lines typed over. A last line
      whose tail survived follows the tail to the last inserted line, which is also how lines
      joined by Delete or Backspace end up as one: the bookmark made first keeps it.
  */
  function moveBookmarks(marks, changes) {
    var lines = marks.map(function (mark) { return mark.line; });

    changes.forEach(function (change) {
      var range = change.range;
      var startLine = range.startLineNumber;
      var startColumn = range.startColumn;
      var endLine = range.endLineNumber;
      var endColumn = range.endColumn;
      var parts = change.text.split(/\r\n|\r|\n/);
      var added = parts.length - 1;
      var removed = endLine - startLine;
      var lineForLine = added >= removed;
      var claimed = {};

      for (var i = 0; i < marks.length; i++) {
        var line = lines[i];
        if (line === null || line < startLine) { continue; }

        if (line > endLine) {
          lines[i] = line + added - removed;
          continue;
        }

        if (removed === 0) {
          if (startColumn === 1 && endColumn === 1 && added > 0) { lines[i] = line + added; }
          continue;
        }

        var found = findInChange(parts, startColumn, marks[i], line - startLine, claimed);

        if (found >= 0) {
          claimed[found] = true;
          lines[i] = startLine + found;
          continue;
        }

        if (line === startLine) {
          if (startColumn === 1 && !lineForLine) { lines[i] = null; }
        } else if (line < endLine) {
          if (!lineForLine) { lines[i] = null; }
        } else if (endColumn === 1 || endColumn <= marks[i].length) {
          // Some of the line is left, or all of it: a range that ends at column 1 took only the
          // line break before it, which is what deleting the line above does to an empty line.
          lines[i] = startLine + added;
        } else if (!lineForLine) {
          lines[i] = null;
        }
      }
    });

    return lines;
  }

  function trackBookmarks(id, e) {
    var tab = state.tabs[id];
    if (!tab) { return; }

    var versionBefore = tab.bookmarkSeenVersion;
    var version = tab.model.getAlternativeVersionId();
    tab.bookmarkSeenVersion = version;

    // A replacement is the host's to relocate (displaceBookmarks), and so is everything typed
    // before its answer arrives: the snapshot describes text that is no longer there.
    if (tab.bookmarkReplacing || tab.bookmarkAwaiting !== null || e.isFlush) { return; }

    var restore = e.isUndoing || e.isRedoing ? bookmarkVersion(tab, version) : null;
    if (!tab.bookmarks.length && !restore) { return; }

    var lines = moveBookmarks(tab.bookmarks, e.changes);
    var moved = [];
    var gone = false;

    tab.bookmarks.forEach(function (mark, i) {
      if (lines[i] === null) { gone = true; return; }

      var copy = copyBookmarks([mark])[0];
      copy.line = lines[i];
      moved.push(copy);
    });

    /*
      Undo or redo onto a version kept in the map puts back exactly what was there - the bookmark
      on a line Ctrl+Shift+K took, or everything a Format moved. A bookmark made since that
      snapshot was kept is not in it, and stays where the tracker just put it.
    */
    var next = moved;

    if (restore) {
      var known = {};
      restore.marks.forEach(function (mark) { known[mark.id] = true; });

      next = copyBookmarks(restore.marks).concat(moved.filter(function (mark) { return !known[mark.id]; }));
    }

    var settled = settleBookmarks(next, tab.model.getLineCount());

    // The version before an edit that took a bookmark, so that Ctrl+Z brings it back.
    if (gone || settled.dropped.length) { rememberBookmarkVersion(tab, versionBefore, tab.bookmarks); }

    var placesBefore = bookmarkPlaces(tab.bookmarks);
    var reportBefore = JSON.stringify(bookmarkMarksPayload(tab.bookmarks));

    tab.bookmarks = settled.kept;
    refreshBookmarkText(tab);

    /*
      Drawn again whatever was decided, because the decorations may have gone somewhere else: a
      block pasted over itself leaves every line where it was and every decoration collapsed to
      its end. The rail only follows a bookmark that changed line, and the host only hears of one
      that changed at all.
    */
    inkBookmarks(tab);

    if (id === state.activeTabId && bookmarkPlaces(tab.bookmarks) !== placesBefore) { scheduleBookmarkRail(); }
    if (JSON.stringify(bookmarkMarksPayload(tab.bookmarks)) !== reportBefore) { scheduleBookmarkReport(id); }
  }

  function bookmarkPlaces(marks) {
    return marks.map(function (mark) { return mark.id + ':' + mark.line; }).join(',');
  }

  /*
    Runs a whole-document replacement and hands its bookmarks to the host (D4.1).

    Before any text moves: the pending report is canceled, because it describes the old text, and
    the version and the text are noted, so undo can put the bookmarks back exactly. Afterwards the
    generation is raised, the bookmarks are hidden, and the host is told, with the text from before
    and the text now, which is what a line diff needs; it answers with setBookmarks. Sending both
    texts keeps the host's call sites out of it: none of them has to remember the old one.

    A second replacement before the first is answered sends the same bookmarks again, with the text
    from before the first, since that is the text their lines count in.
  */
  function displaceBookmarks(id, replace) {
    var tab = state.tabs[id];
    var awaiting = tab && tab.bookmarkAwaiting !== null;

    if (!tab || (!awaiting && !tab.bookmarks.length)) {
      replace();
      return;
    }

    cancelBookmarkReport(tab);

    var versionBefore = tab.model.getAlternativeVersionId();
    var textBefore = awaiting ? tab.bookmarkTextBefore : tab.model.getValue();

    tab.bookmarkReplacing = true;
    try { replace(); } finally { tab.bookmarkReplacing = false; }

    var versionAfter = tab.model.getAlternativeVersionId();

    // The same text: nothing moved.
    if (versionAfter === versionBefore) { return; }

    if (!awaiting) { rememberBookmarkVersion(tab, versionBefore, tab.bookmarks); }

    tab.bookmarkGeneration += 1;
    tab.bookmarkAwaiting = tab.bookmarkGeneration;
    tab.bookmarkTextBefore = textBefore;
    drawBookmarks(id);

    post('bookmarksDisplaced', {
      documentId: id,
      generation: tab.bookmarkGeneration,
      versionAfter: versionAfter,
      textBefore: textBefore,
      textAfter: tab.model.getValue(),
      marks: bookmarkMarksPayload(tab.bookmarks)
    });
  }

  /*
    Puts a tab's bookmarks where the host says they are: found again on opening, relocated after a
    replacement, put back by Undo Clear, or emptied by a clear.

    With a generation it answers bookmarksDisplaced, and an answer overtaken by a later replacement
    is dropped - another is on its way. Without one the host is placing them on its own account,
    and the generation is raised so that a report already on its way describing the old set is
    refused. Either way the result is reported straight back, carrying the generation, so the host
    learns which one is current.
  */
  function setBookmarks(id, marks, generation) {
    var tab = state.tabs[id];
    if (!tab) { return; }

    if (typeof generation === 'number') {
      if (generation !== tab.bookmarkGeneration) { return; }
    } else {
      tab.bookmarkGeneration += 1;
    }

    cancelBookmarkReport(tab);
    tab.bookmarkAwaiting = null;
    tab.bookmarkTextBefore = '';

    // Deleted from the Bookmarks window while this answer was on its way (removeBookmarkById).
    var dropped = tab.bookmarkDropped || {};
    tab.bookmarkDropped = null;

    var placed = (marks || []).filter(function (mark) {
      return mark && mark.id && typeof mark.line === 'number' && !dropped[String(mark.id)];
    }).map(function (mark) {
      return { id: String(mark.id), line: mark.line, text: '', length: 0, moved: !!mark.moved };
    });

    tab.bookmarks = settleBookmarks(placed, tab.model.getLineCount()).kept;
    refreshBookmarkText(tab);

    var present = {};
    tab.bookmarks.forEach(function (mark) { present[mark.id] = true; });
    forgetBookmarkIds(tab, function (markId) { return present[markId]; });

    // So a redo back onto this version, after an undo past it, finds these again.
    rememberBookmarkVersion(tab, tab.model.getAlternativeVersionId(), tab.bookmarks);

    if (state.bookmarkArrival && state.bookmarkArrival.tabId === id && !present[state.bookmarkArrival.id]) {
      state.bookmarkArrival = null;
    }

    drawBookmarks(id);
    reportBookmarks(id);
  }

  // ---- toggling

  function toggleBookmarkAt(id, line) {
    var tab = state.tabs[id];

    // Not while a replacement's answer is on its way: the host's answer would overwrite it.
    if (!tab || tab.bookmarkAwaiting !== null) { return; }

    line = clamp(line, 1, tab.model.getLineCount());

    var index = -1;
    for (var i = 0; i < tab.bookmarks.length; i++) {
      if (tab.bookmarks[i].line === line) { index = i; break; }
    }

    var added = index < 0;

    if (added) {
      tab.bookmarks.push({ id: newBookmarkId(), line: line, text: '', length: 0, moved: false });
      refreshBookmarkText(tab);
    } else {
      var removedId = tab.bookmarks.splice(index, 1)[0].id;

      forgetBookmarkIds(tab, function (markId) { return markId !== removedId; });

      if (state.bookmarkArrival && state.bookmarkArrival.id === removedId) { state.bookmarkArrival = null; }
    }

    drawBookmarks(id);
    reportBookmarks(id, { toggled: { added: added, line: line } });
  }

  /*
    The Bookmarks window's Delete. By id, because only this side knows which line the bookmark is
    on now; reported at once, as a toggle is. Any tab, not only the one in front.

    While a replacement's answer is on its way, the answer was worked out from the bookmarks as
    they were and would bring this one back. So it is noted instead, and setBookmarks leaves it
    out of the answer when it arrives.
  */
  function removeBookmarkById(id, markId) {
    var tab = state.tabs[id];
    if (!tab) { return; }

    if (tab.bookmarkAwaiting !== null) {
      tab.bookmarkDropped = tab.bookmarkDropped || {};
      tab.bookmarkDropped[markId] = true;
      return;
    }

    var before = tab.bookmarks.length;
    tab.bookmarks = tab.bookmarks.filter(function (mark) { return mark.id !== markId; });
    if (tab.bookmarks.length === before) { return; }

    forgetBookmarkIds(tab, function (each) { return each !== markId; });

    if (state.bookmarkArrival && state.bookmarkArrival.id === markId) { state.bookmarkArrival = null; }

    drawBookmarks(id);
    reportBookmarks(id);
  }

  /*
    Ctrl+F2. In Preview view the caret is out of sight and may be on line 1, so there is no honest
    line to toggle (D16): the host is asked to say so instead.
  */
  function toggleBookmarkAtCaret() {
    if (!state.editor || !state.activeTabId) { return; }

    if (state.viewMode === 'Preview') {
      post('bookmarkStatus', { documentId: state.activeTabId, status: 'toggleInPreview' });
      return;
    }

    var position = state.editor.getPosition();
    if (position) { toggleBookmarkAt(state.activeTabId, position.lineNumber); }
  }

  // ---- navigation (D6)

  function bookmarksByLine(tab) {
    if (tab.bookmarkAwaiting !== null) { return []; }

    return tab.bookmarks.slice().sort(function (a, b) { return a.line - b.line; });
  }

  /*
    The line F2 counts from. In the source pane, the caret's. In Preview view the caret is hidden,
    so it is the bookmark last arrived at while the preview has not been scrolled since, and
    otherwise the line at the top of the preview. Not read back after a jump: near the end of the
    page the preview cannot put a line at its top, so reading the top line again would find the
    same bookmark every time.
  */
  function bookmarkStartLine(id, tab) {
    if (state.viewMode === 'Preview') {
      var arrival = state.bookmarkArrival;

      if (arrival && arrival.tabId === id && Math.abs(els.previewPane.scrollTop - arrival.scrollTop) <= 2) {
        for (var i = 0; i < tab.bookmarks.length; i++) {
          if (tab.bookmarks[i].id === arrival.id) { return tab.bookmarks[i].line; }
        }
      }

      return previewLineToSource(previewTopLine());
    }

    var position = state.editor ? state.editor.getPosition() : null;
    return position ? position.lineNumber : 0;
  }

  function gotoBookmark(direction, crossFiles) {
    var id = state.activeTabId;
    var tab = id ? state.tabs[id] : null;
    if (!tab || !state.editor) { return; }

    var marks = bookmarksByLine(tab);
    var from = bookmarkStartLine(id, tab);
    var target = null;
    var i;

    if (direction > 0) {
      for (i = 0; i < marks.length; i++) {
        if (marks[i].line > from) { target = marks[i]; break; }
      }
    } else {
      for (i = marks.length - 1; i >= 0; i--) {
        if (marks[i].line < from) { target = marks[i]; break; }
      }
    }

    if (target) {
      revealBookmarkLine(id, target);
      return;
    }

    // Past the last bookmark here: the host takes it on to the next file that has some.
    if (crossFiles) {
      post('bookmarkBoundary', { documentId: id, direction: direction > 0 ? 'next' : 'previous' });
      return;
    }

    if (!marks.length) {
      post('bookmarkStatus', { documentId: id, status: 'none' });
      return;
    }

    revealBookmarkLine(id, direction > 0 ? marks[0] : marks[marks.length - 1]);
    post('bookmarkStatus', { documentId: id, status: 'wrapped', direction: direction > 0 ? 'next' : 'previous' });
  }

  /*
    Goes to a bookmark's line. The caret goes to the line's start, and the pane being read moves:

    - Source view, or split view reading the source: the editor, revealed in the center only when
      the line is off screen, so a bookmark already in view does not jerk the page. With sync on
      the preview is told directly, because a reveal that scrolled nothing fires no sync.
    - Preview view, or split view with sync off and the preview last in use: the preview, with
      its line at the top; the caret moves silently.
  */
  function revealBookmarkLine(id, mark) {
    var tab = state.tabs[id];
    if (!state.editor || !tab || id !== state.activeTabId) { return; }

    // The half a jump lands in. See navigationEditor.
    var editor = navigationEditor();

    var line = clamp(mark.line, 1, tab.model.getLineCount());
    var previewMoves = state.viewMode === 'Preview'
      || (state.viewMode === 'SideBySide' && !state.scrollSync && state.focusedPane === 'Preview');

    editor.setPosition({ lineNumber: line, column: 1 });

    if (previewMoves) {
      scrollPreviewToLine(sourceLineToPreview(line));
    } else {
      editor.revealLineInCenterIfOutsideViewport(line);
      syncEditorToPreview();
    }

    state.bookmarkArrival = { tabId: id, id: mark.id, scrollTop: els.previewPane.scrollTop };
    post('bookmarkArrived', { documentId: id, id: mark.id });
  }

  function gotoBookmarkKey(direction, crossFiles) {
    return function () { gotoBookmark(direction, crossFiles); };
  }

  // ---- the gutter (D13)

  /*
    A click in the glyph margin toggles the line, and the pointer over an unmarked line shows
    where a bookmark would go. The glyph margin is its own column, so this works with line numbers
    off, and on a read-only document: a bookmark is not text.
  */
  function wireBookmarkGutter(monaco, editor) {
    var types = monaco.editor.MouseTargetType;
    var hint = editor.createDecorationsCollection();

    function glyphLine(e) {
      return e.target.type === types.GUTTER_GLYPH_MARGIN && e.target.position ? e.target.position.lineNumber : 0;
    }

    editor.onMouseDown(function (e) {
      var line = glyphLine(e);
      if (!line || !e.event.leftButton || !state.activeTabId) { return; }

      hint.clear();
      toggleBookmarkAt(state.activeTabId, line);
    });

    editor.onMouseMove(function (e) {
      var line = glyphLine(e);
      var tab = state.activeTabId ? state.tabs[state.activeTabId] : null;

      var marked = tab && tab.bookmarks.some(function (mark) { return mark.line === line; });

      if (!line || !tab || marked || tab.bookmarkAwaiting !== null) {
        hint.clear();
        return;
      }

      hint.set([{
        range: new monaco.Range(line, 1, line, 1),
        options: { isWholeLine: true, glyphMarginClassName: 'mq-bookmark-hint' }
      }]);
    });

    editor.onMouseLeave(function () { hint.clear(); });
    editor.onDidChangeModel(function () { hint.clear(); });
  }

  // ---- the preview rail (D14)

  /*
    One tick per bookmark beside the preview's scroll bar, at the bookmark's height in the whole
    page, the way the editor's overview ruler places its ticks. The rail sits over the pane rather
    than inside it, because the pane is the scroller and a strip inside it would scroll away. It
    takes no pointer, so the scroll bar under it still works, and it is outside the article, so
    nothing copied, exported or printed carries it.

    Redrawn at most once a frame, from a new render, a resize of the article (a diagram or a
    picture arriving changes the page's height), a change of view and any bookmark change.
  */
  var bookmarkRailFrame = 0;

  function scheduleBookmarkRail() {
    if (bookmarkRailFrame) { return; }

    bookmarkRailFrame = requestAnimationFrame(function () {
      bookmarkRailFrame = 0;
      drawBookmarkRail();
    });
  }

  function drawBookmarkRail() {
    var rail = els.bookmarkRail;
    if (!rail) { return; }

    var tab = state.activeTabId ? state.tabs[state.activeTabId] : null;
    var marks = tab && state.viewMode !== 'Source' ? bookmarksByLine(tab) : [];
    var height = els.previewPane.scrollHeight;
    var map = marks.length && height > 0 ? lineMap() : [];
    var html = '';

    /*
      The ticks belong on the scroll bar's track, between its two arrows, not the pane's whole
      height: placed over the whole height, a bookmark near the top sat on or above the top
      arrow. The system scroll bar's arrow buttons are square, as tall as the bar is wide, and
      that width is what the pane loses to it. An overlay scroll bar takes no width, and then
      there is no arrow to step around.
    */
    var arrow = clamp(els.previewPane.offsetWidth - els.previewPane.clientWidth, 0, 24);

    /*
      Along the track, a tick is placed between the document's first block and its last, not
      over the page's whole height: the page also holds its bottom margin and the room below
      the last line, so a bookmark on the last line stopped well short of the bottom. Measured
      this way the first line sits at the top of the track and the last at the bottom, the way
      the editor's overview ruler spreads its lines.
    */
    var first = map.length ? map[0].top : 0;
    var span = map.length ? map[map.length - 1].top - first : 0;

    if (map.length) {
      marks.forEach(function (mark) {
        var top = interpolate(map, sourceLineToPreview(mark.line), 'line', 'top');
        var fraction = span > 0 ? clamp((top - first) / span, 0, 1) : 0;

        html += '<span class="mq-bookmark-rail__tick" style="top:calc(' + arrow + 'px + '
          + fraction.toFixed(5) + ' * (100% - ' + (arrow * 2) + 'px))"></span>';
      });
    }

    if (rail.innerHTML !== html) { rail.innerHTML = html; }
  }

  var handlers = {
    /*
      Every theme's palettes and the one in force. The host sends this first, ahead of its
      queue, each time the page reports ready - so it is in place before the first tab opens,
      and again on a page rebuilt after a crash. And whenever one of the user's own themes is
      added, edited or removed, which is when it can find a document already on the page.
    */
    setColorThemes: function (p) {
      var themes = {};

      (p.themes || []).forEach(function (theme) {
        themes[theme.id] = { light: theme.light, dark: theme.dark };
      });

      var before = diagramColorsInForce();

      state.colorThemes = themes;
      state.colorThemesRevision += 1;
      state.colorTheme = p.currentId || 'default';
      state.exportColorTheme = p.exportId || state.colorTheme;
      diagramTheme = state.colorTheme;
      applyColorTheme();

      // The theme's id can be the one it was with other colors behind it, so a pending redraw,
      // which goes by the id, would not happen: whether to redraw is settled here.
      clearTimeout(diagramTimer);
      diagramTimer = 0;

      if (before !== diagramColorsInForce() && els.preview.querySelector('pre.mermaid')) { redrawDiagrams(); }
    },

    /*
      The paper spec: type and space on paper, as custom properties (PaperSpec.Css in Domain).
      The print rules in app.css read them and fall back to the screen's own values where they
      are absent - the cheatsheet and an exported HTML file never receive them. One <style> of
      its own, written whole each time, the way color-theme.js writes the theme.
    */
    setPaper: function (p) {
      var style = document.getElementById('mq-paper');

      if (!style) {
        style = document.createElement('style');
        style.id = 'mq-paper';
        document.head.appendChild(style);
      }

      style.textContent = p.css || '';
    },

    /*
      The theme exports are drawn in: print and PDF through the stylesheet, the clipboard copy
      while it measures, and every diagram's output drawing - which are drawn again now, because
      whether a block needs one at all can have changed with it.
    */
    setExportColorTheme: function (p) {
      if (p.id === state.exportColorTheme) { return; }

      state.exportColorTheme = p.id;
      applyColorTheme();

      if (els.preview.querySelector('pre.mermaid')) { redrawDiagrams(); }
    },

    /// A different theme for every document: picked from the menu, or previewed from the gallery.
    setColorTheme: function (p) {
      state.colorTheme = p.id;
      applyColorTheme();

      // The text recolors from the stylesheet at once. Diagrams carry their colors in the
      // drawing and are drawn again - straight away for a theme that was picked, and only once
      // the pointer has rested for a gallery preview, so sweeping across the cards does not
      // redraw every diagram for every card on the way.
      scheduleDiagramRedraw(p.preview ? DIAGRAM_PREVIEW_REST : 0);
    },

    openTab: function (p) {
      openTab(p.id, p.text || '', p.html || '');
      reportLayout('openTab');
    },

    /// Names the diagrams that have a pop-out window open and so are worth reporting.
    watchDiagrams: function (p) {
      setWatchedDiagrams(p.items || []);

      // A window may have opened onto a document that is not the one on screen, or onto a
      // diagram whose markup has moved on since; this pushes the current state at it.
      reportDiagrams();
    },

    activateTab: function (p) {
      state.documentBaseUrl = p.documentBaseUrl || '';
      // The last folder's list names files by their path from it; here the same path may be
      // another file. The host sends this folder's list straight after.
      changedPictures.entries = [];
      setPrintSource(p.documentPath || '');
      activateTab(p.id, p.documentPath || '');
    },

    closeTab: function (p) {
      // Before the tab goes: afterwards there is nothing left to say which document it was.
      reportDiagramsGone(p.id);
      closeTab(p.id);
    },

    updatePreview: function (p) {
      var tab = state.tabs[p.id];
      if (!tab) { return; }

      tab.html = p.html || '';

      // A background tab keeps its new HTML but is not redrawn until it is shown.
      if (p.id === state.activeTabId) {
        applyPreviewHtml(tab.html, false);
      }
    },

    setTabText: function (p) {
      var tab = state.tabs[p.id];
      if (!tab) { return; }

      state.suppressEditorEvents = true;
      if (tab.model.getValue() !== p.text) {
        // setValue resets every editor showing the model; each half gets its place back.
        var places = p.id === state.activeTabId ? saveEditorPlaces(tab.model) : [];

        displaceBookmarks(p.id, function () { tab.model.setValue(p.text); });
        restoreEditorPlaces(tab.model, places);

        // setValue throws the undo stack away, and the snapshots kept for it with it.
        tab.bookmarkVersions = [];
      }
      state.suppressEditorEvents = false;

      tab.html = p.html || '';

      if (p.id === state.activeTabId) {
        state.lastHtml = null;
        applyPreviewHtml(tab.html, false);
        emitStats();

        // setValue throws the undo stack away, so the toolbar's Undo has to be told to go
        // gray. Nothing else will say so: the change event above is suppressed for
        // host-driven writes, and that is what normally carries the caret state.
        emitCaretState();
      }
    },

    clearSurface: function () {
      clearSurface();
    },

    setViewMode: function (p) {
      /*
        Read before anything moves. The pane about to be hidden measures zero from here on, and
        the one that stays is about to be laid out at a different width, so this is the last
        moment either of them can be asked where the reader is. See captureModeSwitch.
      */
      forgetPlaceBeforeSync();
      beginModeSwitch(captureModeSwitch(state.viewMode, p.mode));

      state.viewMode = p.mode;
      els.root.setAttribute('data-view', p.mode);
      state.lineMapDirty = true;

      if (p.mode === 'SideBySide') { restoreActiveBlock(); } else { clearActiveBlock(); }

      // The rail has nothing to say in Source view, and is drawn again for the others.
      scheduleBookmarkRail();

      // Guarded, because Monaco answers this call with its scroll event before it returns, and
      // the editor's scroll handler would read that as the user moving and throw the placement
      // above away. See layingOutForModeSwitch.
      if (state.editor) {
        layingOutForModeSwitch = true;
        try { layoutEditors(); } finally { layingOutForModeSwitch = false; }
      }

      // The split itself stays as it was; Preview view only hides it. Coming back, a pane of a
      // different height may need the bar moved to keep both halves' line.
      if (p.mode !== 'Preview') { clampSourceSplit(); } else { reportSourceSplitIfChanged(); }

      /*
        A Find command that was waiting for this. The pane has just been laid out, so the
        widget has somewhere to open and focus() has something to land on; running it any
        earlier is what parking it was for. See runFindCommand.
      */
      if (state.pendingFind && p.mode !== 'Preview') {
        var pending = state.pendingFind;
        state.pendingFind = null;
        applyFindCommand(pending.command, pending.seed);
      }

      /*
        And the panes put back under what they were showing, by whichever rule reanchorPreview
        picks: the line read above where the mode change carried one, the preview's own block
        anchor otherwise. The pane has just been laid out at a different width, so the same
        document is a different height above the fold and the pixel count it was scrolled to no
        longer points at the same paragraph - which is how a heading clicked in the outline
        slides off the top of a widening pane.

        A frame on, so that what the decision reads is the new layout and not the old one:
        the editor has been told to lay out but has not done it yet, and the article has not
        been through a pass at its new width either. Nothing is seen moving, because a frame
        requested from here still runs before that layout is painted.
      */
      requestAnimationFrame(reanchorPreview);

      // Temporary diagnostic for the blank-preview report. Reads the pane after layout has
      // settled, so it distinguishes "no content" from "content the user cannot see".
      requestAnimationFrame(function () {
        try {
          var pane = els.previewPane;
          var active = state.tabs[state.activeTabId] || {};

          report('info', 'view=' + p.mode
            + ' domHtml=' + (els.preview.innerHTML || '').length
            + ' children=' + els.preview.childElementCount
            + ' tabHtml=' + ((active.html || '').length)
            + ' pane=' + Math.round(pane.clientWidth) + 'x' + Math.round(pane.clientHeight)
            + ' scrollTop=' + Math.round(pane.scrollTop)
            + ' scrollH=' + Math.round(pane.scrollHeight)
            + ' article=' + Math.round(els.preview.clientWidth) + 'x' + Math.round(els.preview.clientHeight)
            + ' tab=' + (state.activeTabId || 'none'));
        } catch (err) {
          report('warning', 'View-mode diagnostic failed', err && err.message);
        }
      });
    },

    pictureChanged: function (p) {
      var bytes;

      try {
        var text = atob(p.data || '');
        bytes = new Uint8Array(text.length);
        for (var i = 0; i < text.length; i++) { bytes[i] = text.charCodeAt(i); }
      } catch (err) {
        return;
      }

      var earlier = changedPictures.blobs[p.key];
      changedPictures.blobs[p.key] = URL.createObjectURL(new Blob([bytes], { type: p.type || '' }));

      if (earlier) { URL.revokeObjectURL(earlier); }
    },

    changedPictures: function (p) {
      changedPictures.entries = (p && p.entries) || [];
      applyChangedPictures();
    },

    setTheme: function (p) {
      state.theme = p.theme;
      document.documentElement.setAttribute('data-theme', p.theme === 'Dark' ? 'dark' : 'light');

      /*
        The two colors a match is drawn in come from the host, not from app.css: the Find
        All window paints the same pair with WinUI brushes, and the app keeps them in one
        place - MatchColors in the app project - rather than writing them down twice.

        They are put into the palette as custom properties so everything downstream reads
        them the way it reads every other color: defineThemes below, and any stylesheet
        rule that wants them. Set on the element rather than in a rule, so they hold in
        both themes and there is nothing to re-point.
      */
      if (p.selection) {
        document.documentElement.style.setProperty('--mq-selection', p.selection);
      }

      if (p.selectionText) {
        document.documentElement.style.setProperty('--mq-selection-text', p.selectionText);
      }

      /*
        Marqora's teal, on the same terms and for the same reason: the outline row and the
        Find All tint are WinUI, so the color is chosen once in AccentColors and this page is
        told. Two properties rather than one - the shade for the theme on screen, and the
        light shade print uses whatever the window is wearing, because paper is white. The
        :root block in app.css maps them onto --mq-accent; everything downstream reads that
        and needs to know nothing about either.
      */
      if (p.accent) {
        document.documentElement.style.setProperty('--mq-accent-screen', p.accent);
      }

      if (p.accentPrint) {
        document.documentElement.style.setProperty('--mq-accent-print', p.accentPrint);
      }

      /*
        The review comment types' colors (ReviewCommentTypes on the host), as --mq-comment-<token>,
        in the shade for the theme on screen. One shade only: print hides every badge, and the
        shared page takes its colors from the host's stylesheet, not from here.
      */
      if (p.commentTypes) {
        Object.keys(p.commentTypes).forEach(function (token) {
          document.documentElement.style.setProperty('--mq-comment-' + token, p.commentTypes[token]);
        });
      }

      if (state.monaco) {
        defineThemes(state.monaco);
        state.monaco.editor.setTheme(monacoThemeName());
      }

      // Light mode drops the ink, dark mode lays it down; either way the selection that is
      // already on screen has to be repainted rather than waiting for the next one.
      paintSelectionForeground();

      // Diagrams bake their colors into the SVG, so they must be produced again. The
      // module stays loaded; only its theme configuration is replaced.
      mermaidCache = {};
      reinitializeMermaid();
      redrawDiagrams();
    },

    setZoom: function (p) {
      if (p.pane === 'Source') { applySourceZoom(p.percent, false); }
      else { applyPreviewZoom(p.percent, false); }
    },

    // The format brush, armed or not. The host owns the state;
    // this page only shows it and reports where the paint goes.
    setFormatBrush: function (p) {
      state.formatBrush = !!p.armed;
      document.body.classList.toggle('mq-format-brush', state.formatBrush);
    },

    setScrollSync: function (p) {
      setScrollSyncEnabled(!!p.enabled);
    },

    /*
      Whether the outline panel is open and wants to know where the preview is.

      Turning it on reports straight away rather than waiting for a scroll: the panel has
      just appeared and has to highlight something, and the document may not be touched for
      a while. The remembered line is cleared first so that report is never suppressed as a
      repeat of one sent before the panel was closed.
    */
    setOutlineTracking: function (p) {
      state.outlineTracking = !!p.enabled;
      state.reportedViewportLine = -1;

      if (state.outlineTracking) { reportViewportLine(); }
    },

    setWordWrap: function (p) {
      state.wordWrap = !!p.enabled;

      if (state.editor) { setEditorOptions({ wordWrap: p.enabled ? 'on' : 'off' }); }

      // Nothing wraps when wrapping is off, so the markers go with it.
      updateWrapGlyphs();
    },

    setLineNumbers: function (p) {
      if (state.editor) { setEditorOptions({ lineNumbers: p.enabled ? 'on' : 'off' }); }
      updateWrapGlyphs();
    },

    /*
      Whether this tab's document takes typing.

      Kept on the tab rather than applied and forgotten, because one editor serves every tab:
      the option belongs to the editor, the answer belongs to the document, and the two are only
      the same while that tab is the one in front. activateTab reapplies it, which is what stops
      a marked document handing its read-only state to whatever tab is opened next.

      domReadOnly as well as readOnly: without it the textarea Monaco keeps underneath still
      accepts input and the caret still blinks, so the editor looks willing and silently is not.
    */
    setReadOnly: function (p) {
      var tab = state.tabs[p.documentId];
      if (!tab) { return; }

      tab.readOnly = !!p.readOnly;

      if (p.documentId === state.activeTabId) { applyTabReadOnly(tab); }
    },

    setShowWhitespace: function (p) {
      if (state.editor) {
        setEditorOptions({ renderWhitespace: p.enabled ? 'all' : 'selection' });
      }
    },

    setWrapGlyph: function (p) {
      state.showWrapGlyph = !!p.enabled;
      updateWrapGlyphs();
    },

    /*
      Everything the preferences dialog owns, in one message.

      The View-menu toggles above each arrive on their own because each is driven by its own
      menu item. These arrive together because they are set together, and because several of
      them are CSS custom properties rather than editor options - handling them one at a time
      would mean a message per property for no gain.

      A font family of null clears the custom property rather than writing an empty one,
      which is what hands the stylesheet's own stack back. Writing '' would leave a declared
      but empty family, and Monaco would then render in whatever it falls back to instead of
      in --mq-font-mono.
    */
    applyPreferences: function (p) {
      var root = document.documentElement;

      setFontProperty(root, '--mq-font-mono', p.sourceFont);
      setFontProperty(root, '--mq-font-ui', p.previewFont);

      if (p.previewFontSize) {
        root.style.setProperty('--mq-preview-base', String(p.previewFontSize) + 'px');
      }

      // Zero means no limit, which is the shipped behavior: the preview fills its pane.
      if (p.previewMaxWidth > 0) {
        root.style.setProperty('--mq-preview-measure', String(p.previewMaxWidth) + 'px');
      } else {
        root.style.removeProperty('--mq-preview-measure');
      }

      state.continueLists = p.continueLists !== false;
      state.repeatListNumbers = p.repeatListNumbers === true;
      state.tableEditingKeys = p.tableEditingKeys !== false;
      state.alignTablesAsYouType = p.alignTablesAsYouType !== false;
      state.pasteTabularAsTable = p.pasteTabularAsTable === true;

      // Only on a change: a redraw is from the cache, but it still walks every diagram.
      var separateLabels = p.separateDiagramLabels !== false;
      if (separateLabels !== state.separateDiagramLabels) {
        state.separateDiagramLabels = separateLabels;
        redrawDiagrams();
      }

      // Only on a change as well: this runs for every preference, and a font tweak must not
      // place the panes. A change places the preview by the new rule at once, so the choice
      // shows while Preferences is still open; syncEditorToPreview checks the view and sync.
      var scrollFollow = p.scrollFollow === 'Caret' ? 'Caret' : 'Scrolling';
      if (scrollFollow !== state.scrollFollow) {
        state.scrollFollow = scrollFollow;
        if (state.editor) { syncEditorToPreview(); }
      }

      state.sourceFontBase = p.sourceFontSize || SOURCE_BASE_FONT_PX;

      // The band is per half: only the active one draws it while the source is split.
      state.lineBand = p.highlightCurrentLine === false ? 'none' : 'line';

      if (state.editor) {
        setEditorOptions({
          // The zoom is folded back in here: this runs whenever a preference changes, and
          // the user may well be zoomed at the time.
          fontSize: state.sourceFontBase * (state.sourceZoom / 100),
          fontFamily: getComputedStyle(root).getPropertyValue('--mq-font-mono').trim(),
          tabSize: p.tabSize || 4,
          insertSpaces: p.insertSpaces !== false,
          minimap: { enabled: !!p.minimap },
          autoClosingBrackets: p.autoCloseBrackets === false ? 'never' : 'languageDefined',
          autoClosingQuotes: p.autoCloseBrackets === false ? 'never' : 'languageDefined',
          autoSurround: p.autoCloseBrackets === false ? 'never' : 'languageDefined'
        });

        applyLineBands();
        clampSourceSplit();
      }

      // A font or measure change moves every line, so the source-to-preview map is stale.
      state.lineMapDirty = true;
      updateWrapGlyphs();

      // The chosen font may not be installed, in which case something else is on screen.
      // The dialog is open right now and is the only thing that can say so.
      reportResolvedFonts();
    },

    editorCommand: function (p) {
      runEditorCommand(p.command);
    },

    /*
      The first of the request-and-reply messages in the bridge. Export needs the preview
      exactly as rendered, diagrams and math included, so the host asks for it and matches
      the reply by request id rather than assuming the next message back is the answer.
    */
    /*
      The document as the paged print host lays it out.

      Not requestRenderedHtml's markup, which is the HTML export's: that restores the remote
      pictures the "not shown" chips stand in for, and printing it in another view was weighed
      and rejected for exactly that (Architecture.md, Screen and output, decision 3). This keeps
      the chips, takes the light drawings and drops review marks - what the printer paints
      today, serialized. With it go the theme stylesheet color-theme.js wrote and the root's own
      properties (the accent), because the print page has no host of its own to ask.
    */
    requestPrintHtml: function (p) {
      whenOutputReady().then(function () {
        var theme = document.getElementById('mq-theme');
        var paper = document.getElementById('mq-paper');

        post('printHtml', {
          requestId: p.requestId,
          data: JSON.stringify({
            html: outputMarkup(withoutCommentMarks(els.preview.cloneNode(true))).innerHTML,
            themeCss: theme ? theme.textContent : '',
            paperCss: paper ? paper.textContent : '',
            rootStyle: document.documentElement.getAttribute('style') || '',
            diagramErrors: diagramErrors()
          })
        });
      });
    },

    /*
      Answers once the preview's current render has finished - diagrams, math and code - and
      every diagram carries its output drawing. The app never sends it: it prints a preview the
      reader has already watched settle. The CLI's headless host opens a document and asks for
      its output straight away, so it asks this first. A render that failed still answers; what
      it left behind is what there is to print, as it would be on screen.
    */
    requestRenderSettled: function (p) {
      lastRender.catch(function () { /* reported where it failed */ })
        .then(whenOutputReady)
        .then(function () {
          post('renderSettled', { requestId: p.requestId, data: 'settled' });
        });
    },

    requestRenderedHtml: function (p) {
      // Without comment marks: the HTML export, Word and the diagram artifacts are the
      // document, not a review of it. Only requestReviewHtml keeps them. With the light
      // drawings, once they are all in: this markup is leaving the app.
      whenOutputReady().then(function () {
        var boxes = htmlBlockBoxes(els.preview);
        var markup = outputMarkup(withoutCommentMarks(withoutBlockedChips(els.preview)));

        stampHtmlBlockBoxes(markup, boxes);

        post('renderedHtml', {
          requestId: p.requestId,
          html: markup.innerHTML
        });
      });
    },

    /*
      A reviewer's comments on a document: the whole list, every time it changes. Drawn now if
      the document is on screen and its render has settled, and otherwise when it is.
    */
    setReview: function (p) {
      var tab = state.tabs[p.documentId];
      if (!tab) { return; }

      tab.review = p.active ? { active: true, comments: p.comments || [] } : null;

      if (p.documentId === state.activeTabId) {
        if (!p.active) { hideCommentButton(); }
        applyTabReadOnly(tab);
        applyCommentMarks();
      }
    },

    revealComment: function (p) {
      if (p.documentId === state.activeTabId) { revealComment(p.id); }
    },

    /// The pointer is over a comment's card in the sidebar, or has left it (no id).
    hoverComment: function (p) {
      if (p.documentId === state.activeTabId) { lightComment(p.id || null); }
    },

    /// Ctrl+Shift+M pressed while the window rather than this page had the keyboard.
    captureComment: function (p) {
      requestComment(!!(p && p.quiet));
    },

    /// The diagram menu's Comment on Diagram, for the diagram numbered as the menu was told.
    commentOnDiagram: function (p) {
      requestDiagramComment(els.preview.querySelector('pre.mermaid[data-mq-index="' + Number(p && p.index) + '"]'));
    },

    requestReviewHtml: function (p) {
      // The shared page is read away from the app, so its diagrams are the light drawings.
      whenOutputReady().then(function () {
        var placed = [];

        post('reviewHtml', {
          requestId: p.requestId,
          html: buildReviewHtml(p.documentId, p.notes || [], placed),
          placed: placed
        });
      });
    },

    /*
      One diagram as a PNG: the preview menu's Copy as PNG, and the pictures the Word export
      and Copy as Rich Text put where a diagram was.

      The light drawing, rasterized from its markup by the same code the pop-out window uses
      - see diagram-raster.js - so a diagram copied from the page and the same diagram copied
      from its own window are one picture. An empty reply is still a reply: the host is
      waiting on this id and would otherwise sit there until its timeout.

      `copy` is the menu item asking, which gets a margin around the drawing; the Word export
      and rich-text copy do not. See toPngBase64 in diagram-raster.js.
    */
    requestDiagramPng: function (p) {
      whenOutputReady().then(function () {
        var diagram = diagramByHash(p.hash);
        var svg = diagram ? outputSvgOf(diagram) : null;

        if (!svg) { return ''; }

        var raster = window.mqDiagramRaster;
        return raster.markupToPngBase64(svg.outerHTML, 2, p.copy ? raster.copyMargin : 0);
      }).then(function (data) {
        post('diagramPng', { requestId: p.requestId, data: data });
      }).catch(function (err) {
        report('warning', 'A diagram could not be rasterized', err && err.message);
        post('diagramPng', { requestId: p.requestId, data: '' });
      });
    },

    /*
      One equation as a PNG, for the Word export's fallback: an equation the exporter cannot
      turn into a Word equation goes in as this picture of it rather than as its TeX source.
      Found by its block's line and its place among that
      block's equations, as the exporter counts them. An empty reply when there is nothing to
      draw - the exporter then writes the source, as it always did.
    */
    requestMathPng: function (p) {
      var equation = equationAt(p.line, p.ordinal);

      (equation ? mathPngOf(equation) : Promise.resolve('')).then(function (data) {
        post('mathPng', { requestId: p.requestId, data: data });
      }).catch(function (err) {
        report('warning', 'An equation could not be drawn for the Word export', err && err.message);
        post('mathPng', { requestId: p.requestId, data: '' });
      });
    },

    /// One diagram's light drawing as markup, for Copy as SVG and the Word export, with its
    /// styles written onto it (svgWithPresentation).
    requestDiagramSvg: function (p) {
      whenOutputReady().then(function () {
        var diagram = diagramByHash(p.hash);
        var svg = diagram ? outputSvgOf(diagram) : null;

        post('diagramSvg', { requestId: p.requestId, data: svg ? svgWithPresentation(svg).outerHTML : '' });
      });
    },

    /*
      Gets this page ready for a print or a PDF, answering when it is.

      Two things. The shape of the printable area the user chose goes on the root, where the
      print stylesheet holds every diagram to one page with it. And the answer waits until
      every diagram carries its light drawing, because one made a moment too late would print
      dark. The print stylesheet does the rest.
    */
    prepareForPrint: function (p) {
      // A shape, not a size: see the print block in app.css for why inches will not do.
      if (p.pageRatio > 0) {
        document.documentElement.style.setProperty('--mq-print-page-ratio', String(p.pageRatio));
      }

      // The PDF's Title and the print job's name. Left in place afterwards: it names the
      // document on screen, and the next tab sets its own.
      if (p.title) {
        document.title = p.title;
      }

      whenOutputReady().then(function () {
        post('outputReady', { requestId: p.requestId, data: 'ready' });
      });
    },


    /*
      The same treatment for a document that is not on screen, which is what a Folio of a
      dozen tabs needs eleven times over.

      The markup arrives already through Markdig; what it still lacks is everything the page
      does afterwards - mermaid, KaTeX and highlight.js - and those run here or not at all.
      The work happens in a container of its own, so the preview the reader is looking at is
      never touched and its scroll position, line map and diagram numbering all survive.

      Deliberately not `rewriteRelativeUrls`: that resolves against whichever document the
      preview is showing, and this is some other document's markup. Its images are embedded
      by the host, which knows where each one came from because it planned the Folio.
    */
    requestExportHtml: function (p) {
      var host = document.createElement('div');

      host.className = 'mq-preview';
      host.innerHTML = p.html || '';

      /*
        Off-screen rather than detached, and rather than display:none.

        Mermaid draws inside its own frame and is indifferent, but KaTeX and any future
        pass are not promised to be, and a node with no layout has no measurements to take.
        This is the same trade mermaid-frame.html makes, for the same reason.
      */
      host.style.position = 'absolute';
      host.style.left = '-10000px';
      host.style.top = '0';
      host.style.width = '48em';
      document.body.appendChild(host);

      function finish() {
        var html = host.innerHTML;

        host.remove();
        post('exportHtml', { requestId: p.requestId, html: html });
      }

      wrapWideTables(host);

      Promise.all([renderDiagrams(host, true), renderMath(host), highlightCode(host)])
        .then(finish)
        .catch(function (err) {
          report('warning', 'A document could not be fully rendered for export', err && err.message);
          finish();
        });
    },

    requestSelectionRange: function (p) {
      var range = selectedLineRange();

      post('selectionRange', {
        requestId: p.requestId,
        startLine: range ? range.startLine : -1,
        endLine: range ? range.endLine : -1
      });
    },

    requestEditContext: function (p) {
      post('editContext', editContext(p));
    },

    /*
      Squiggles for broken links, missing images and the style rules the formatter would
      fix. Markers hang off the model rather than the editor, so a tab that is not on
      screen can be marked up without being brought forward, exactly as updatePreview
      already updates its HTML.
    */
    setDiagnostics: function (p) {
      setMarkers(p.id, 'marqora-lint', p.markers);
    },

    clearDiagnostics: function () {
      clearMarkers('marqora-lint');
    },

    /*
      Misspellings, drawn as decorations rather than as markers.

      Markers would bring a hover that repeats what the squiggle already says, an Alt+F8 peek
      panel to dismiss, a "No quick fixes available" line that is untrue, and a place in the
      document's problem count beside the dead links - which is a different kind of thing. A
      decoration draws the line and brings none of it. See app.css for the squiggle itself.

      Like markers, decorations hang off the model, so a tab that is not on screen can be marked
      up without being brought forward.
    */
    setSpelling: function (p) {
      var tab = state.tabs[p.id];
      if (!tab || !tab.model || !state.monaco) { return; }

      var issues = p.issues || [];
      var ink = [];

      for (var i = 0; i < issues.length; i++) {
        var issue = issues[i];

        ink.push({
          // The host counts from zero; Monaco counts from one. Converted here, as applyEdits
          // does, rather than on the way out.
          range: new state.monaco.Range(
            issue.line + 1,
            issue.start + 1,
            issue.line + 1,
            issue.start + issue.length + 1),
          options: {
            inlineClassName: issue.repeated ? 'mq-repeated-word' : 'mq-misspelled',
            description: 'marqora-spelling',
            // Typing at either edge of a flagged word should not drag the squiggle along with
            // it; the next check will say where the word now ends.
            stickiness: state.monaco.editor.TrackedRangeStickiness.NeverGrowsWhenTypingAtEdges,

            /*
              A tick in the scrollbar for every misspelling, so a document can be scanned for
              them without scrolling through it. Markers gave these for nothing; a decoration
              has to ask.

              Named as a theme color rather than given a hex value, so Monaco resolves it
              against whichever theme is in force and the ticks follow a theme change with no
              re-check. editorInfo.foreground is set from --mq-tick-spelling in defineThemes -
              the ruler's red rather than the squiggle's, which app.css explains: the same claim
              at two sizes does not want the same number, and the squiggle reds and ambers were
              near enough the same darkness that their ticks read as two dark smudges.

              The right lane, and it keeps it. Blocked pictures have the left and the link
              findings have the center, so nothing this app draws can hide a misspelling. See the
              note in setLinkFindings for why spelling is the one that does not move: the center
              lane is shared with Monaco's find matches and word-occurrence highlights, and
              clicking a misspelling to fix it is exactly what fills that lane.
            */
            overviewRuler: {
              color: { id: 'editorInfo.foreground' },
              position: state.monaco.editor.OverviewRulerLane.Right
            }
          }
        });
      }

      tab.spellInk = tab.model.deltaDecorations(tab.spellInk || [], ink);
    },

    clearSpelling: function () {
      for (var id in state.tabs) {
        if (Object.prototype.hasOwnProperty.call(state.tabs, id)) {
          var tab = state.tabs[id];

          if (tab.model && tab.spellInk && tab.spellInk.length) {
            tab.spellInk = tab.model.deltaDecorations(tab.spellInk, []);
          }
        }
      }
    },

    /*
      Dead links, images and anchors.

      Decorations rather than markers, and for once that is not only about chrome. A marker's
      hover carries a "View Problem" row and a "No quick fixes available" line, both of which
      are noise here - but the deciding reason is that each of these has a specific repair, and
      Marqora offers it on the right-click menu the way it offers spelling corrections. See
      setSpelling above for the same argument about the same kind of hover.

      The message does not ride along as a hoverMessage, though it did at first. Monaco merges
      every contribution at a position in an order nothing here controls, so a one-line message
      and a 320px image thumbnail came out in whichever order it chose - and the message lost,
      landing below the fold where nobody found it. Hovering a squiggle and being shown only the
      picture explains nothing about why the squiggle is there. registerImageHover reads these
      findings itself and composes the whole hover, message first.

      Ids and findings are kept parallel: deltaDecorations returns them in the order they went
      in, so linkInk[i] is the decoration for linkFindings[i]. The decoration is what knows where
      the reference is after an edit; the finding is what knows the target and the kind.
    */
    setLinkFindings: function (p) {
      var tab = state.tabs[p.id];
      if (!tab || !tab.model || !state.monaco) { return; }

      var links = p.links || [];
      var ink = [];

      for (var i = 0; i < links.length; i++) {
        var link = links[i];

        // Alt text is the odd kind: nothing is broken, so it wears a quieter mark - gray and
        // dotted rather than colored. It does earn a tick, in that same gray; the note by the
        // overviewRuler block below says why that argument was reversed.
        var isHint = link.kind === 'MissingAltText';

        /*
          A picture that will not appear here is the fourth kind of claim, and it needed its own
          mark rather than borrowing one.

          Red is wrong, amber is broken, gray is incomplete - and this is none of the three. The
          address is valid, the file is there, the author meant every character of it, and on
          GitHub it renders. Wearing the dead-link mark would say the document is broken, which
          is not true and is exactly the way to teach somebody that the amber marks can be
          ignored. See app.css for what it looks like and why.
        */
        var isBlocked = link.kind === 'RemoteMedia' || link.kind === 'OutsideFolder';

        var options = {
          inlineClassName: isBlocked
            ? 'mq-unrenderable'
            : (isHint ? 'mq-missing-alt' : 'mq-dead-link'),
          description: 'marqora-link',

          // No hoverMessage. Monaco merges every contribution at a position in an order nothing
          // here controls, so this message and the image thumbnail from the hover provider came
          // out in whichever order Monaco felt like - and the message, being one line against a
          // 320px picture, ended up below the fold where nobody found it. The provider reads
          // these findings itself and composes the whole hover, message first.

          // Typing at either edge must not drag the mark along with the text; the next check
          // will say where the reference now ends.
          stickiness: state.monaco.editor.TrackedRangeStickiness.NeverGrowsWhenTypingAtEdges,

          /*
            A tick in the scrollbar for every finding, so a long document can be scanned without
            being scrolled. Missing alt text gets one too - an accessibility pass is exactly the
            job of "find all of them", and a mark you cannot locate is a mark you ignore - but in
            a quieter color, because it reports something incomplete rather than something broken.
            Named as theme colors so all of them follow a theme change with nothing re-checked.

            A blocked picture earns one as well, in a violet of its own. It was left out at first,
            on the grounds that a README's row of build badges would stripe the ruler and cost the
            amber ticks the only thing they are good for, which is being rare enough to notice.
            That was the wrong fix for a real problem: without a tick the only way to find one of
            these in a thousand-line document is to scroll the whole thing looking for an
            underline, and a mark nobody can find explains nothing. The right fix is the separate
            color - a tick has no texture, so dotted and wavy are identical at two pixels wide and
            hue is nearly all the reader has to tell one claim from another.

            Nearly all, and no longer quite all: the lanes below now say as much as the color
            does, and between them a tick is placed as well as painted. The colors themselves are
            the ruler's own rather than the squiggles' - see --mq-tick-spelling in app.css for the
            measurement that forced that, and note that this violet was the first to discover it.
          */
          overviewRuler: {
            color: {
              id: isBlocked
                ? 'editorError.foreground'
                : (isHint ? 'editorHint.foreground' : 'editorWarning.foreground')
            },

            /*
              Blocked pictures ride in the left lane, these in the center, spelling in the right.

              The ruler is three lanes wide and the whole app had been using one of them, so two
              findings a couple of lines apart landed on the same few pixels and whichever was
              drawn second won. A misspelling on line 887 was enough to hide a blocked picture on
              889 completely - not crowd it, hide it, with nothing on screen to say a second mark
              was ever there. Blocked pictures took the left lane first, which fixed that one
              collision and left the other two claims sharing the right.

              One lane each now, which is the whole ruler spent: three categories, three lanes,
              and no mark of this app's can hide another at any distance. Spelling stays where it
              has always been rather than moving to the free lane, and that is the choice worth
              defending. The center is not really free - Monaco draws its own find matches and
              word-occurrence highlights there - so whoever takes it gets a lane that floods the
              moment the Find widget opens or a word is selected. Misspellings are the numerous
              kind, the kind somebody scans the ruler for, and the kind whose ticks you click one
              after another - which selects a word, which fills the center. Handing them the
              contested lane would have been a lane they could not use at the one moment they
              were being used. These three are few by comparison, so they pay the rent.

              Alt text rides here too, in its own gray. It is the fourth color and the only
              passenger: it can lose a collision to a broken link, which is the cheapest pair in
              the set to lose, and it can hide neither a misspelling nor a blocked picture.
            */
            position: isBlocked
              ? state.monaco.editor.OverviewRulerLane.Left
              : state.monaco.editor.OverviewRulerLane.Center
          }
        };

        ink.push({
          // The host counts from zero; Monaco counts from one.
          range: new state.monaco.Range(
            link.line + 1,
            link.start + 1,
            link.line + 1,
            link.start + link.length + 1),
          options: options
        });
      }

      tab.linkInk = tab.model.deltaDecorations(tab.linkInk || [], ink);
      tab.linkFindings = links;
    },

    setLinkTargets: function (p) {
      var tab = state.tabs[p.id];
      if (!tab) { return; }

      tab.linkTargets = p.paths || [];
    },

    clearLinkFindings: function () {
      for (var id in state.tabs) {
        if (Object.prototype.hasOwnProperty.call(state.tabs, id)) {
          var tab = state.tabs[id];

          if (tab.model && tab.linkInk && tab.linkInk.length) {
            tab.linkInk = tab.model.deltaDecorations(tab.linkInk, []);
          }

          tab.linkFindings = [];
        }
      }
    },

    /*
      Answered whatever happens, a throw included: the host waits for the answer before it
      reports what the command did, and holds the next command back while it waits.
    */
    applyEdits: function (p) {
      var applied = false;

      try {
        applied = applyEdits(p.edits, p.selection, p.version, p.id);
      } finally {
        if (p.requestId) { post('editsApplied', { requestId: p.requestId, applied: applied }); }
      }
    },

    /*
      Like setTabText, but as an undoable edit rather than a wholesale reset.

      The formatter uses this so Ctrl+Z takes a reformat back in one step. Editor events are
      suppressed because the host already knows the new text - it produced it - and echoing
      it back would render the document a second time for nothing.
    */
    replaceText: function (p) {
      var tab = state.tabs[p.id];

      // Reported rather than ignored. A formatted document that silently fails to arrive
      // looks exactly like a formatter that decided there was nothing to do, and the two
      // need telling apart from the log alone.
      if (!tab) {
        report('warning', 'replaceText: no editor model for tab ' + p.id);
        return;
      }

      state.suppressEditorEvents = true;
      displaceBookmarks(p.id, function () { replaceAllText(p.id, p.text || ''); });
      state.suppressEditorEvents = false;

      tab.html = p.html || '';

      if (p.id === state.activeTabId) {
        state.lastHtml = null;
        applyPreviewHtml(tab.html, false);
        emitStats();

        // A reformat is one undoable edit, so Undo has to come back to life - and every
        // mark around the caret may have moved. As with setTabText, the change event that
        // would normally report both is suppressed for host-driven writes.
        emitCaretState();
      }
    },

    // ---- bookmarks. See the bookmarks section above.

    /// A document's bookmarks, from the host: { documentId, marks, generation? }.
    setBookmarks: function (p) {
      setBookmarks(p.documentId, p.marks, p.generation);
    },

    /// Clear Bookmarks in Document, Clear All and the window's Remove, for an open document.
    clearBookmarks: function (p) {
      setBookmarks(p.documentId, [], undefined);
    },

    /// The Bookmarks window's Delete, for an open document: { documentId, id }.
    removeBookmark: function (p) {
      removeBookmarkById(p.documentId, p.id);
    },

    /// The menu's and the toolbar's Toggle Bookmark; the host has already grayed it in Preview view.
    toggleBookmark: function () {
      toggleBookmarkAtCaret();
    },

    /// The menu's Next and Previous, here and across files: { direction: 'next' | 'previous', crossFiles }.
    gotoBookmark: function (p) {
      gotoBookmark(p.direction === 'previous' ? -1 : 1, !!p.crossFiles);
    },

    /*
      Goes to one bookmark of the document in front: { documentId, id } from the Bookmarks
      window, or { documentId, which: 'first' | 'last' } when moving between files has just
      brought this document forward. By id, never by a line the host stored: only this side knows
      where the bookmark is now.
    */
    revealBookmark: function (p) {
      var tab = state.tabs[p.documentId];
      if (!tab || p.documentId !== state.activeTabId) { return; }

      var marks = bookmarksByLine(tab);
      var mark = null;

      if (p.id) {
        mark = marks.filter(function (each) { return each.id === p.id; })[0] || null;
      } else if (marks.length) {
        mark = p.which === 'last' ? marks[marks.length - 1] : marks[0];
      }

      if (mark) {
        revealBookmarkLine(p.documentId, mark);
      } else {
        post('bookmarkStatus', { documentId: p.documentId, status: 'none' });
      }
    },

    requestSelection: function (p) {
      if (state.viewMode === 'Preview') { post('command', { name: 'showSource' }); }

      var text = currentSelectionText();

      if (p.cut) { deleteSelection(); }

      post('selectionCopied', { text: text });
    },

    /*
      The preview's half of the clipboard story.

      Same reply message as the editor's, because the host does the same thing with it -
      the clipboard is written host-side, since a browser only honours a copy during a
      trusted gesture and a click on a native menu is not one.

      Unlike requestSelection this does not pull the source pane into view: the user is
      copying from the preview and has no reason to be moved off it.
    */
    requestPreviewSelection: function () {
      var dom = window.getSelection();
      var text = '';

      if (dom && !dom.isCollapsed && dom.rangeCount > 0
          && els.preview.contains(dom.getRangeAt(0).commonAncestorContainer)) {
        text = dom.toString();
      }

      post('selectionCopied', { text: text });
    },

    /*
      The same question asked of the markup rather than the words: whatever is selected in
      the preview, as HTML, or the whole document when nothing is.

      The selected range is cloned into a detached element so its markup can be read
      without disturbing the live one. Rendering has already happened either way, so
      diagrams come across as inline SVG and code keeps its highlighting.
    */
    requestPreviewHtml: function (p) {
      var dom = window.getSelection();
      var text = '';
      var source = els.preview;

      if (dom && !dom.isCollapsed && dom.rangeCount > 0
          && els.preview.contains(dom.getRangeAt(0).commonAncestorContainer)) {
        source = document.createElement('div');
        source.className = 'mq-preview';
        source.appendChild(dom.getRangeAt(0).cloneContents());

        text = dom.toString();
      }

      // Order matters. withoutBlockedChips hands back a clone, which the next two are free to
      // rewrite; the math is reduced before the styles are measured, so nothing is spent
      // inlining a computed style onto spans that are about to be dropped.
      post('previewHtml', {
        requestId: p.requestId,
        html: withInlineStyles(withMathmlOnly(withoutCommentMarks(outputMarkup(withoutBlockedChips(source))))),
        text: text
      });
    },

    selectAllInPreview: selectAllInPreview,

    insertText: function (p) {
      if (!isInFront(p.id)) { return; }
      if (state.viewMode === 'Preview') { post('command', { name: 'showSource' }); }

      insertAtCursor(p.text || '');
    },

    /*
      A folder panel image dropped on the window (WP-8). The web view does not take a drag that
      starts inside the app, so the host takes the drop and sends the point here, in CSS pixels.
      Only a point over the source pane inserts anything: the preview never changes the source.
      The link goes in at the line and column under the point as one undoable edit, and the
      caret lands after it, as a drop into any editor leaves it.
    */
    insertTextAtPoint: function (p) {
      // The half under the drop, which becomes the active one: the text goes where it was let go.
      var editor = state.editor ? editorAtPoint(p.x, p.y) : null;
      var model = editor && editor.getModel();
      if (!model || state.viewMode === 'Preview') { return; }

      var hit = document.elementFromPoint(p.x, p.y);
      if (!hit || !editor.getDomNode().contains(hit)) { return; }

      setActiveHalf(halfOf(editor));

      var target = editor.getTargetAtClientPoint(p.x, p.y);
      var position = target && target.position;

      if (!position) {
        var last = model.getLineCount();
        position = { lineNumber: last, column: model.getLineMaxColumn(last) };
      }

      var text = String(p.text || '');
      var range = new state.monaco.Range(position.lineNumber, position.column, position.lineNumber, position.column);

      editor.pushUndoStop();
      editor.executeEdits('marqora-drop', [{ range: range, text: text, forceMoveMarkers: true }]);
      editor.pushUndoStop();

      var end = position.column + text.length;
      editor.setSelection(new state.monaco.Range(position.lineNumber, end, position.lineNumber, end));
      editor.focus();
    },

    /*
      Insert Reference from the source pane's menu. The host sends the finished link for the
      caret case; with a selection, the selected words are kept as the link's text and only the
      anchor comes from the host. Decided here, at the edit, because this is where the selection
      actually is - the host only heard about it at the right-click.

      The selection goes in as written rather than escaped: it is already markdown, the author's
      own, and escaping it would change what it says.
    */
    // The Insert menu's route to the picker. Answered with referenceRequested, as Ctrl+R is.
    requestReference: function () {
      requestReferenceAtCaret();
    },

    // Copy Table As's list from the chrome's Ctrl+Shift+Alt+C. Answered with tableCopyRequested.
    requestTableCopy: function () {
      requestTableCopyAtCaret();
    },

    insertReference: function (p) {
      var editor = state.editor;
      var model = editor && editor.getModel();
      var selection = editor && editor.getSelection();

      if (!model || !selection || !p.slug || !isInFront(p.id)) { return; }

      var text = selection.isEmpty()
        ? (p.link || '')
        : '[' + model.getValueInRange(selection) + '](#' + p.slug + ')';

      insertAtCursor(text);
    },

    resetSplitter: function () {
      if (splitterReset) { splitterReset(); }
    },

    /*
      Jump to the top or the bottom.

      The host decides which pane to move and whether both should go, so the rule about
      following the active pane lives in one place rather than being split across the two
      sides of the bridge.
    */
    scrollToEdge: function (p) {
      cancelModeSwitch();

      var toEnd = p.edge === 'end';
      var both = p.both === true;
      var wantsPreview = both || p.pane !== 'Source';
      var wantsSource = both || p.pane === 'Source';

      if (wantsPreview) {
        beginSync('source');
        els.previewPane.scrollTop = toEnd ? els.previewPane.scrollHeight : 0;
      }

      if (wantsSource && state.editor) {
        var editor = navigationEditor();
        var model = editor.getModel();

        if (model) {
          // revealLine rather than setScrollTop: the editor knows where a line sits once
          // wrapping is taken into account, which a raw offset would not.
          var line = toEnd ? model.getLineCount() : 1;
          editor.revealLine(line);
          editor.setPosition({ lineNumber: line, column: 1 });
        }
      }
    },

    setSplitterPosition: function (p) {
      document.documentElement.style.setProperty('--mq-split', String(clamp(p.position, 0.15, 0.85)));
      state.lineMapDirty = true;
      layoutEditors();
    },

    scrollToLine: function (p) {
      cancelModeSwitch();

      if (state.editor) {
        // At the top, not near it. revealLineNearTop leaves a gap above of whichever is
        // larger, five lines or a fifth of the pane, so the heading lands somewhere between
        // a fifth and a third of the way down depending on how tall the pane happens to be -
        // while scrollPreviewToLine below puts that same heading at the very top of the
        // preview. One heading, two panes, two places. A heading is the start of a section
        // and what sits above it is the section just left, so both panes go to the top.
        //
        // Except for a heading inside the final screenful, which the source pane cannot lift
        // any higher than its own scrolling allows now that scrollBeyondLastLine is off. The
        // preview still takes it to the top, so those ones land in two places again - but by
        // then the whole tail of the document is on screen in both panes, which is what the
        // click was after.
        var line = p.line + 1;
        var editor = navigationEditor();
        editor.revealRangeAtTop(new state.monaco.Range(line, 1, line, 1));
        editor.setPosition({ lineNumber: line, column: 1 });
      }
      beginSync('source');
      scrollPreviewToLine(p.line);
    },

    /*
      Selects a span in the source pane and shows it, for a result picked in the Find All
      window.

      The id is a guard rather than a lookup. Results are a snapshot of documents that go on
      being edited and switched between, so a pick can arrive after the editor has moved to
      another tab, and selecting the range on whichever model happens to be current would
      put a selection somewhere nobody pointed at. The host activates the right tab first;
      this drops anything that still does not match.

      The preview is left alone deliberately. Revealing the range scrolls the editor, and the
      editor's own scroll handler already carries the preview along when sync is on. A match
      that was on screen already scrolls nothing, which is the right answer for both panes.
    */
    selectRange: function (p) {
      if (!state.editor || state.activeTabId !== p.id) { return; }

      // The half a jump lands in, which takes the keyboard below only when asked. See
      // navigationEditor.
      var editor = navigationEditor();

      cancelModeSwitch();

      // Nothing here asks for the source pane. A selection on a pane that is not on screen
      // is an answer the user cannot see, so the host puts the shell into split view first
      // and only then sends this - by which time setViewMode has already laid the editor
      // out, and revealing the line below scrolls a pane that has a size.

      var range = {
        startLineNumber: p.line + 1,
        startColumn: p.column + 1,
        endLineNumber: (p.endLine === undefined ? p.line : p.endLine) + 1,
        endColumn: (p.endColumn === undefined ? p.column + p.length : p.endColumn) + 1
      };

      editor.setSelection(range);

      /*
        Centered for a search result, at the top for a place picked out of a report.

        A match is read with the text around it, and centering keeps that context on both
        sides - it also leaves a match that was already on screen exactly where it was, which
        is what makes stepping through results readable.

        A row in the export report is not a match but a starting point: the reader is going
        there to fix something, and what they need is everything from that line downwards. So
        it is lifted to the top, the same way the outline lifts a heading - and for the same
        reason, spelled out in scrollToLine above.
      */
      if (p.atTop) {
        editor.revealRangeAtTop(range);
      } else {
        editor.revealRangeInCenterIfOutsideViewport(range);
      }

      // Only when the user asked to be taken there. Stepping through a results list leaves
      // the keyboard in the Find All window, where the next arrow key belongs.
      if (p.focus) { editor.focus(); }
    },

    /*
      Puts the keyboard in one of the two panes.

      The pane asked for is the one that last had it, which the host tracks from the
      paneFocused messages below. It can name a pane that is not on screen - the view mode
      may have changed since, or the keyboard may have been in the preview when the window
      was put into source-only view - and a hidden pane cannot take the keyboard. The view
      mode is known here and not there, so the fallback is decided here: whichever pane is
      actually showing gets it.

      The XAML half of this is done before the message is sent. Monaco's focus() moves the
      caret within the page, but if the WebView2 element does not hold XAML focus the page
      never sees a keystroke at all; see FocusWebView in WebViewPreviewHost.
    */
    focusPane: function (p) {
      var wantPreview = p.pane === 'Preview';

      if (state.viewMode === 'Source') { wantPreview = false; }
      else if (state.viewMode === 'Preview') { wantPreview = true; }
      else if (!wantPreview && p.keepPreviewSelection && hasPreviewSelection()) {
        // The page has one selection, and the editor would take it along with the keyboard.
        // The host asked for the source, so it is told which pane has the keyboard instead.
        wantPreview = true;
        state.focusedPane = 'Preview';
        post('paneFocused', { pane: 'Preview' });
      }

      // preventScroll: this is handing back a keyboard, not a request to go anywhere, and
      // the pane is already where the user left it.
      if (wantPreview) { els.preview.focus({ preventScroll: true }); }
      else if (state.editor) { navigationEditor().focus(); }
    },

    /*
      View > Split Source and its window-side keys: { action: 'toggle' | 'even' }. The shell's own
      copies of the keys call the same functions without a round trip.
    */
    setSourceSplit: function (p) {
      requestSourceSplit(p.action);
    },

    // F6 and Shift+F6 pressed while the window, not the page, held the keyboard.
    cyclePanes: function (p) {
      cyclePanes(p.direction === 'previous' ? -1 : 1);
    },

    // F12 from the window or a menu: the same request the key makes in the page.
    goToReference: function () {
      goToReference();
    },

    goToNextUse: function () {
      goToNextUse();
    },

    revealReference: function (p) {
      revealReference(p);
    }
  };

  if (webview) {
    webview.addEventListener('message', function (e) {
      var message = e.data;

      if (typeof message === 'string') {
        try { message = JSON.parse(message); } catch (err) { return; }
      }

      var handler = handlers[message.type];
      if (!handler) { return; }

      try {
        handler(message.payload || {});
      } catch (err) {
        report('error', 'Handler ' + message.type + ' failed: ' + err.message, err.stack);
      }
    });
  }

  // ------------------------------------------------------------------- boot

  require.config({ paths: { vs: 'vendor/monaco/vs' } });

  require(['vs/editor/editor.main'], function () {
    try {
      // Monaco is fully loaded, so the AMD marker has done its job and now only gets in
      // the way of the libraries loaded later. See releaseAmdMarker above.
      releaseAmdMarker();

      createEditor(window.monaco).catch(function (err) {
        report('error', 'Editor start-up failed: ' + err.message, err.stack);
      });
    } catch (err) {
      report('error', 'Editor creation failed: ' + err.message, err.stack);
    }
  }, function (err) {
    report('error', 'Monaco failed to load', err && err.message);
    els.boot.querySelector('.mq-boot__label').textContent = 'Editor failed to load';
  });
}());
