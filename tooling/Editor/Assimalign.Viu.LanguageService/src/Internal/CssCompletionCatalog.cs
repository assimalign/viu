using System;
using System.Collections.Generic;

namespace Assimalign.Viu.LanguageService;

/// <summary>
/// The CSS vocabulary style-block completion offers ([V01.01.12.07]): properties with their keyword
/// values, value functions, pseudo-classes and pseudo-elements, and at-rules. Component style blocks
/// are standard CSS, so the vocabulary is the W3C CSS specifications'
/// (<see href="https://www.w3.org/Style/CSS/specs.en.html">W3C CSS specifications index</see>); the
/// only Viu-owned entries are the scoped-style selector functions <c>:deep()</c>, <c>:global()</c>,
/// and <c>:slotted()</c>, specified by <c>[STY-1]</c>.
/// </summary>
/// <remarks>
/// The catalog is deliberately curated rather than exhaustive: it carries the properties authors
/// write in component styles and the keywords that are the property's own (lengths, colors, and
/// numbers are typed, not picked). An unknown property still completes the CSS-wide keywords and
/// the value functions, so a missing entry degrades to less help, never to wrong help.
/// </remarks>
internal static class CssCompletionCatalog
{
    /// <summary>A property, its one-line description, and its own keyword values.</summary>
    internal sealed record CssProperty(string Name, string Description, IReadOnlyList<string> Keywords);

    /// <summary>A named entry with a one-line description.</summary>
    internal sealed record CssEntry(string Name, string Description);

    private static readonly string[] AlignmentKeywords =
        ["normal", "stretch", "center", "start", "end", "flex-start", "flex-end", "baseline", "self-start", "self-end"];

    private static readonly string[] DistributionKeywords =
        ["normal", "center", "start", "end", "flex-start", "flex-end", "left", "right", "space-between", "space-around", "space-evenly", "stretch"];

    private static readonly string[] BorderStyleKeywords =
        ["none", "hidden", "solid", "dashed", "dotted", "double", "groove", "ridge", "inset", "outset"];

    private static readonly string[] OverflowKeywords = ["visible", "hidden", "clip", "scroll", "auto"];

    private static readonly string[] SizeKeywords = ["auto", "min-content", "max-content", "fit-content"];

    private static readonly string[] NoKeywords = [];

    /// <summary>The keywords every CSS property accepts.</summary>
    internal static IReadOnlyList<string> WideKeywords { get; } =
        ["inherit", "initial", "unset", "revert", "revert-layer"];

    /// <summary>The properties, ordered by name.</summary>
    internal static IReadOnlyList<CssProperty> Properties { get; } = Sort(
    [
        new("accent-color", "Sets the accent color of form controls.", ["auto"]),
        new("align-content", "Distributes lines or tracks along the cross axis.", DistributionKeywords),
        new("align-items", "Aligns flex or grid children on the cross axis.", AlignmentKeywords),
        new("align-self", "Overrides the parent's align-items for this element.", ["auto", .. AlignmentKeywords]),
        new("animation", "Shorthand for the animation properties.", ["none", "infinite", "alternate", "forwards", "backwards", "both", "ease", "linear"]),
        new("animation-delay", "Delays the start of an animation.", NoKeywords),
        new("animation-direction", "Sets whether an animation plays forwards, backwards, or alternates.", ["normal", "reverse", "alternate", "alternate-reverse"]),
        new("animation-duration", "Sets how long one animation cycle takes.", NoKeywords),
        new("animation-fill-mode", "Sets which styles apply before and after an animation runs.", ["none", "forwards", "backwards", "both"]),
        new("animation-iteration-count", "Sets how many times an animation runs.", ["infinite"]),
        new("animation-name", "Names the @keyframes an animation runs.", ["none"]),
        new("animation-play-state", "Pauses or runs an animation.", ["running", "paused"]),
        new("animation-timing-function", "Sets the easing curve of an animation.", ["ease", "linear", "ease-in", "ease-out", "ease-in-out", "step-start", "step-end"]),
        new("appearance", "Controls native platform styling of form controls.", ["none", "auto"]),
        new("aspect-ratio", "Sets the preferred width-to-height ratio.", ["auto"]),
        new("backdrop-filter", "Applies filter effects to the area behind the element.", ["none"]),
        new("backface-visibility", "Sets whether the back of a 3D-transformed element is visible.", ["visible", "hidden"]),
        new("background", "Shorthand for the background properties.", ["none", "transparent"]),
        new("background-attachment", "Sets whether the background scrolls with the content.", ["scroll", "fixed", "local"]),
        new("background-clip", "Sets the area the background paints into.", ["border-box", "padding-box", "content-box", "text"]),
        new("background-color", "Sets the background color.", ["transparent", "currentcolor"]),
        new("background-image", "Sets one or more background images.", ["none"]),
        new("background-position", "Sets the initial position of background images.", ["top", "right", "bottom", "left", "center"]),
        new("background-repeat", "Sets how background images repeat.", ["repeat", "repeat-x", "repeat-y", "no-repeat", "space", "round"]),
        new("background-size", "Sets the size of background images.", ["auto", "cover", "contain"]),
        new("border", "Shorthand for border width, style, and color.", ["none", .. BorderStyleKeywords]),
        new("border-bottom", "Shorthand for the bottom border.", BorderStyleKeywords),
        new("border-collapse", "Sets whether table cell borders are shared.", ["collapse", "separate"]),
        new("border-color", "Sets the color of all four borders.", ["currentcolor", "transparent"]),
        new("border-left", "Shorthand for the left border.", BorderStyleKeywords),
        new("border-radius", "Rounds the element's corners.", NoKeywords),
        new("border-right", "Shorthand for the right border.", BorderStyleKeywords),
        new("border-spacing", "Sets the distance between separated table cell borders.", NoKeywords),
        new("border-style", "Sets the line style of all four borders.", BorderStyleKeywords),
        new("border-top", "Shorthand for the top border.", BorderStyleKeywords),
        new("border-width", "Sets the width of all four borders.", ["thin", "medium", "thick"]),
        new("bottom", "Sets the bottom offset of a positioned element.", ["auto"]),
        new("box-shadow", "Adds shadows around the element's frame.", ["none", "inset"]),
        new("box-sizing", "Sets whether width and height include padding and border.", ["content-box", "border-box"]),
        new("caret-color", "Sets the color of the text insertion caret.", ["auto", "currentcolor"]),
        new("clear", "Sets whether the element moves below preceding floats.", ["none", "left", "right", "both", "inline-start", "inline-end"]),
        new("clip-path", "Clips the element to a shape.", ["none", "border-box", "padding-box", "content-box", "margin-box"]),
        new("color", "Sets the foreground text color.", ["currentcolor", "transparent"]),
        new("column-gap", "Sets the gap between columns.", ["normal"]),
        new("columns", "Shorthand for column width and count.", ["auto"]),
        new("container", "Shorthand for container name and type.", ["none"]),
        new("container-name", "Names a query container.", ["none"]),
        new("container-type", "Makes the element a size query container.", ["normal", "size", "inline-size"]),
        new("content", "Generates content for ::before and ::after.", ["normal", "none", "open-quote", "close-quote"]),
        new("cursor", "Sets the mouse cursor shown over the element.", ["auto", "default", "pointer", "text", "move", "wait", "progress", "help", "not-allowed", "grab", "grabbing", "crosshair", "zoom-in", "zoom-out", "col-resize", "row-resize", "none"]),
        new("direction", "Sets the text direction.", ["ltr", "rtl"]),
        new("display", "Sets the element's display type and layout.", ["block", "inline", "inline-block", "flex", "inline-flex", "grid", "inline-grid", "flow-root", "contents", "none", "table", "table-row", "table-cell", "list-item"]),
        new("fill", "Sets the fill paint of SVG shapes.", ["none", "currentcolor"]),
        new("filter", "Applies graphical effects such as blur.", ["none"]),
        new("flex", "Shorthand for flex-grow, flex-shrink, and flex-basis.", ["none", "auto"]),
        new("flex-basis", "Sets the initial main size of a flex item.", ["auto", "content", .. SizeKeywords]),
        new("flex-direction", "Sets the direction of the flex main axis.", ["row", "row-reverse", "column", "column-reverse"]),
        new("flex-flow", "Shorthand for flex-direction and flex-wrap.", ["row", "column", "wrap", "nowrap"]),
        new("flex-grow", "Sets how much a flex item grows.", NoKeywords),
        new("flex-shrink", "Sets how much a flex item shrinks.", NoKeywords),
        new("flex-wrap", "Sets whether flex items wrap onto new lines.", ["nowrap", "wrap", "wrap-reverse"]),
        new("float", "Floats the element to one side of its container.", ["none", "left", "right", "inline-start", "inline-end"]),
        new("font", "Shorthand for the font properties.", ["caption", "icon", "menu", "message-box", "small-caption", "status-bar"]),
        new("font-family", "Sets the font family list.", ["serif", "sans-serif", "monospace", "cursive", "fantasy", "system-ui", "ui-sans-serif", "ui-serif", "ui-monospace"]),
        new("font-size", "Sets the font size.", ["xx-small", "x-small", "small", "medium", "large", "x-large", "xx-large", "smaller", "larger"]),
        new("font-style", "Sets normal, italic, or oblique text.", ["normal", "italic", "oblique"]),
        new("font-variant-numeric", "Selects numeric glyph variants.", ["normal", "tabular-nums", "proportional-nums", "lining-nums", "oldstyle-nums", "slashed-zero"]),
        new("font-weight", "Sets the font weight.", ["normal", "bold", "bolder", "lighter", "100", "200", "300", "400", "500", "600", "700", "800", "900"]),
        new("gap", "Sets the gap between grid or flex rows and columns.", ["normal"]),
        new("grid", "Shorthand for the explicit and implicit grid properties.", ["none"]),
        new("grid-area", "Places an item in a named grid area or line range.", ["auto"]),
        new("grid-auto-columns", "Sets the size of implicitly created columns.", ["auto", "min-content", "max-content"]),
        new("grid-auto-flow", "Sets how auto-placed items flow into the grid.", ["row", "column", "dense"]),
        new("grid-auto-rows", "Sets the size of implicitly created rows.", ["auto", "min-content", "max-content"]),
        new("grid-column", "Places an item between column lines.", ["auto", "span"]),
        new("grid-row", "Places an item between row lines.", ["auto", "span"]),
        new("grid-template-areas", "Names the areas of the grid.", ["none"]),
        new("grid-template-columns", "Defines the grid's column tracks.", ["none", "subgrid", "auto", "min-content", "max-content"]),
        new("grid-template-rows", "Defines the grid's row tracks.", ["none", "subgrid", "auto", "min-content", "max-content"]),
        new("height", "Sets the element's height.", SizeKeywords),
        new("inset", "Shorthand for top, right, bottom, and left.", ["auto"]),
        new("isolation", "Creates a new stacking context.", ["auto", "isolate"]),
        new("justify-content", "Distributes flex or grid children along the main axis.", DistributionKeywords),
        new("justify-items", "Aligns grid items within their cells on the inline axis.", ["legacy", .. AlignmentKeywords]),
        new("justify-self", "Overrides the parent's justify-items for this element.", ["auto", .. AlignmentKeywords]),
        new("left", "Sets the left offset of a positioned element.", ["auto"]),
        new("letter-spacing", "Sets the spacing between characters.", ["normal"]),
        new("line-height", "Sets the height of a line box.", ["normal"]),
        new("list-style", "Shorthand for the list marker properties.", ["none", "disc", "circle", "square", "decimal", "inside", "outside"]),
        new("margin", "Sets the outer spacing on all four sides.", ["auto"]),
        new("margin-block", "Sets the block-axis outer spacing.", ["auto"]),
        new("margin-bottom", "Sets the bottom outer spacing.", ["auto"]),
        new("margin-inline", "Sets the inline-axis outer spacing.", ["auto"]),
        new("margin-left", "Sets the left outer spacing.", ["auto"]),
        new("margin-right", "Sets the right outer spacing.", ["auto"]),
        new("margin-top", "Sets the top outer spacing.", ["auto"]),
        new("max-height", "Sets the maximum height.", ["none", .. SizeKeywords]),
        new("max-width", "Sets the maximum width.", ["none", .. SizeKeywords]),
        new("min-height", "Sets the minimum height.", SizeKeywords),
        new("min-width", "Sets the minimum width.", SizeKeywords),
        new("mix-blend-mode", "Sets how the element blends with what is behind it.", ["normal", "multiply", "screen", "overlay", "darken", "lighten", "color-dodge", "color-burn", "difference", "exclusion"]),
        new("object-fit", "Sets how replaced content such as an image fits its box.", ["fill", "contain", "cover", "none", "scale-down"]),
        new("object-position", "Positions replaced content within its box.", ["top", "right", "bottom", "left", "center"]),
        new("opacity", "Sets the element's opacity.", NoKeywords),
        new("order", "Sets the order of a flex or grid item.", NoKeywords),
        new("outline", "Shorthand for the outline properties.", ["none", .. BorderStyleKeywords]),
        new("outline-offset", "Sets the space between the outline and the border.", NoKeywords),
        new("overflow", "Sets what happens to content that overflows the box.", OverflowKeywords),
        new("overflow-wrap", "Sets whether long words may break to prevent overflow.", ["normal", "break-word", "anywhere"]),
        new("overflow-x", "Sets horizontal overflow behavior.", OverflowKeywords),
        new("overflow-y", "Sets vertical overflow behavior.", OverflowKeywords),
        new("overscroll-behavior", "Sets what happens at the edge of a scroll container.", ["auto", "contain", "none"]),
        new("padding", "Sets the inner spacing on all four sides.", NoKeywords),
        new("padding-block", "Sets the block-axis inner spacing.", NoKeywords),
        new("padding-bottom", "Sets the bottom inner spacing.", NoKeywords),
        new("padding-inline", "Sets the inline-axis inner spacing.", NoKeywords),
        new("padding-left", "Sets the left inner spacing.", NoKeywords),
        new("padding-right", "Sets the right inner spacing.", NoKeywords),
        new("padding-top", "Sets the top inner spacing.", NoKeywords),
        new("place-content", "Shorthand for align-content and justify-content.", DistributionKeywords),
        new("place-items", "Shorthand for align-items and justify-items.", AlignmentKeywords),
        new("place-self", "Shorthand for align-self and justify-self.", ["auto", .. AlignmentKeywords]),
        new("pointer-events", "Sets whether the element can be the target of pointer events.", ["auto", "none"]),
        new("position", "Sets the positioning scheme.", ["static", "relative", "absolute", "fixed", "sticky"]),
        new("resize", "Sets whether the user can resize the element.", ["none", "both", "horizontal", "vertical", "block", "inline"]),
        new("right", "Sets the right offset of a positioned element.", ["auto"]),
        new("row-gap", "Sets the gap between rows.", ["normal"]),
        new("scroll-behavior", "Sets whether programmatic scrolling is smooth.", ["auto", "smooth"]),
        new("scroll-snap-align", "Sets the element's snap position in a scroll container.", ["none", "start", "end", "center"]),
        new("scroll-snap-type", "Sets how strictly a scroll container snaps.", ["none", "x", "y", "block", "inline", "both", "mandatory", "proximity"]),
        new("stroke", "Sets the stroke paint of SVG shapes.", ["none", "currentcolor"]),
        new("stroke-width", "Sets the stroke width of SVG shapes.", NoKeywords),
        new("table-layout", "Sets the table layout algorithm.", ["auto", "fixed"]),
        new("text-align", "Sets the horizontal alignment of inline content.", ["start", "end", "left", "right", "center", "justify"]),
        new("text-decoration", "Shorthand for text decoration lines, style, and color.", ["none", "underline", "overline", "line-through"]),
        new("text-overflow", "Sets how clipped overflowing text is signaled.", ["clip", "ellipsis"]),
        new("text-shadow", "Adds shadows to text.", ["none"]),
        new("text-transform", "Sets the capitalization of text.", ["none", "capitalize", "uppercase", "lowercase", "full-width"]),
        new("top", "Sets the top offset of a positioned element.", ["auto"]),
        new("transform", "Applies 2D or 3D transformations.", ["none"]),
        new("transform-origin", "Sets the origin of transformations.", ["top", "right", "bottom", "left", "center"]),
        new("transition", "Shorthand for the transition properties.", ["none", "all", "ease", "linear", "ease-in", "ease-out", "ease-in-out"]),
        new("transition-delay", "Delays the start of a transition.", NoKeywords),
        new("transition-duration", "Sets how long a transition takes.", NoKeywords),
        new("transition-property", "Sets which properties transition.", ["none", "all"]),
        new("transition-timing-function", "Sets the easing curve of a transition.", ["ease", "linear", "ease-in", "ease-out", "ease-in-out", "step-start", "step-end"]),
        new("user-select", "Sets whether the user can select text.", ["auto", "none", "text", "all"]),
        new("vertical-align", "Sets the vertical alignment of an inline or table-cell box.", ["baseline", "sub", "super", "text-top", "text-bottom", "middle", "top", "bottom"]),
        new("visibility", "Shows or hides the element without changing layout.", ["visible", "hidden", "collapse"]),
        new("white-space", "Sets how white space and line breaks are handled.", ["normal", "nowrap", "pre", "pre-wrap", "pre-line", "break-spaces"]),
        new("width", "Sets the element's width.", SizeKeywords),
        new("will-change", "Hints which properties are expected to change.", ["auto", "transform", "opacity", "contents", "scroll-position"]),
        new("word-break", "Sets where lines may break inside words.", ["normal", "break-all", "keep-all"]),
        new("z-index", "Sets the stacking order of a positioned element.", ["auto"]),
    ]);

    /// <summary>The value functions, each with the snippet it inserts.</summary>
    internal static IReadOnlyList<CssEntry> Functions { get; } =
    [
        new("var", "Substitutes the value of a custom property."),
        new("calc", "Computes a value from an arithmetic expression."),
        new("min", "Uses the smallest of a list of values."),
        new("max", "Uses the largest of a list of values."),
        new("clamp", "Clamps a value between a minimum and a maximum."),
        new("rgb", "Defines a color from red, green, and blue channels."),
        new("hsl", "Defines a color from hue, saturation, and lightness."),
        new("oklch", "Defines a color in the perceptual OKLCH space."),
        new("color-mix", "Mixes two colors in a color space."),
        new("url", "References an external resource such as an image."),
        new("linear-gradient", "Creates a linear gradient image."),
        new("radial-gradient", "Creates a radial gradient image."),
        new("repeat", "Repeats a grid track list."),
        new("minmax", "Defines a grid track size range."),
        new("translate", "Moves the element."),
        new("rotate", "Rotates the element."),
        new("scale", "Scales the element."),
    ];

    /// <summary>The pseudo-classes, without the leading colon.</summary>
    internal static IReadOnlyList<CssEntry> PseudoClasses { get; } =
    [
        new("hover", "Matches while a pointer is over the element."),
        new("focus", "Matches while the element has focus."),
        new("focus-visible", "Matches focus the browser decides to show, such as keyboard focus."),
        new("focus-within", "Matches when the element or a descendant has focus."),
        new("active", "Matches while the element is being activated."),
        new("visited", "Matches visited links."),
        new("disabled", "Matches disabled form controls."),
        new("enabled", "Matches enabled form controls."),
        new("checked", "Matches checked checkboxes, radios, and options."),
        new("invalid", "Matches form controls whose value is invalid."),
        new("valid", "Matches form controls whose value is valid."),
        new("required", "Matches required form controls."),
        new("placeholder-shown", "Matches inputs currently showing their placeholder."),
        new("empty", "Matches elements with no children."),
        new("first-child", "Matches the first child of its parent."),
        new("last-child", "Matches the last child of its parent."),
        new("only-child", "Matches an element with no siblings."),
        new("nth-child()", "Matches children by position."),
        new("nth-of-type()", "Matches siblings of the same type by position."),
        new("not()", "Matches elements that match none of the selectors."),
        new("is()", "Matches elements that match any of the selectors."),
        new("where()", "Like :is(), with zero specificity."),
        new("has()", "Matches elements with a descendant matching the selector."),
        new("root", "Matches the document root."),
    ];

    /// <summary>
    /// The scoped-style selector functions a <c>scoped</c> style block accepts, specified by
    /// <c>[STY-1]</c>.
    /// </summary>
    internal static IReadOnlyList<CssEntry> ScopedSelectorFunctions { get; } =
    [
        new("deep()", "Viu scoped styles: moves the scope attribute before an unscoped descendant selector. [STY-1]"),
        new("global()", "Viu scoped styles: emits the inner selector without the scope attribute. [STY-1]"),
        new("slotted()", "Viu scoped styles: selects the native roots of content passed into this component's slots. [STY-1]"),
    ];

    /// <summary>The pseudo-elements, without the leading colons.</summary>
    internal static IReadOnlyList<CssEntry> PseudoElements { get; } =
    [
        new("before", "Generates a box before the element's content."),
        new("after", "Generates a box after the element's content."),
        new("placeholder", "Styles an input's placeholder text."),
        new("selection", "Styles the selected text."),
        new("marker", "Styles a list item's marker."),
        new("backdrop", "Styles the backdrop behind a modal dialog or full-screen element."),
    ];

    /// <summary>The at-rules, without the leading at sign.</summary>
    internal static IReadOnlyList<CssEntry> AtRules { get; } =
    [
        new("media", "Applies rules when a media query matches."),
        new("supports", "Applies rules when the browser supports a feature."),
        new("container", "Applies rules when a container query matches."),
        new("keyframes", "Defines an animation's keyframes. Renamed with the scope hash in scoped blocks. [STY-1]"),
        new("layer", "Declares or populates a cascade layer."),
        new("font-face", "Declares a downloadable font."),
        new("import", "Imports another style sheet."),
    ];

    private static readonly Dictionary<string, CssProperty> PropertiesByName = CreateIndex();

    /// <summary>Finds a property by name, ignoring ASCII case as CSS does.</summary>
    internal static bool TryGetProperty(string name, out CssProperty property)
        => PropertiesByName.TryGetValue(name, out property!);

    private static IReadOnlyList<CssProperty> Sort(CssProperty[] properties)
    {
        Array.Sort(properties, static (left, right) => string.CompareOrdinal(left.Name, right.Name));
        return properties;
    }

    private static Dictionary<string, CssProperty> CreateIndex()
    {
        var index = new Dictionary<string, CssProperty>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in Properties)
        {
            index[property.Name] = property;
        }

        return index;
    }
}
