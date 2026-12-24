// Copyright (c) 2026 Paul Carver
// SPDX-License-Identifier: Apache-2.0

namespace PaulTechGuy.MQ.Themes;

/// <summary>
/// One thing a theme colors: its id, which group it belongs to, what it paints, and - for a
/// slot that is read rather than merely seen - what it must stand out against.
///
/// The id is what a theme file names and what the stylesheet reads, as
/// <c>--mq-theme-&lt;id&gt;</c>. The meaning is written for the person, or the AI, filling in
/// a new theme: it is what the authoring document's slot table is generated from. The label is
/// the short name a message or a list row calls the slot by, such as "Link text".
///
/// A <see cref="Shared"/> slot is one no theme names: its two values come from
/// <c>Shared/text-colors.json</c> and are the same in every theme. These are the colors an
/// author gives their own text, and a word marked red has to stay red whichever theme is on.
/// </summary>
public sealed record ThemeSlot(string Id, string Group, string Label, string Meaning, ContrastRule? Contrast = null, bool Shared = false);

/// <summary>
/// What a slot is read against, and how far it has to stand out.
///
/// <see cref="Against"/> is another slot's id, or one of the two colors no theme owns:
/// <see cref="ThemeSlots.Page"/> and <see cref="ThemeSlots.BodyText"/>. Those belong to the
/// page, which stays neutral in every theme; <see cref="ThemeNeutrals"/> has their values.
/// </summary>
public sealed record ContrastRule(string Against, double Minimum);
