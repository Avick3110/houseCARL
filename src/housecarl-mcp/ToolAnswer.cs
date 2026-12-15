using HousecarlCore;
using HousecarlMcp.Results;
namespace HousecarlMcp;

/// <summary>What a tool body returns: an answer served or refused, which <see cref="Guard"/> renders once — the
/// document as the call's text, a refusal as <c>isError</c>; contract in docs/architecture/tool-call-argument-shim.md.</summary>
/// <remarks>No conversion from <see cref="string"/>: each return names its kind; <see cref="Served"/> takes any string, so the kind is the body's word.</remarks>
internal sealed class ToolAnswer
{
    readonly string? _document;
    readonly string? _message;
    readonly bool _json;
    readonly OrderStamp? _epoch;
    readonly bool _epochLine;
    readonly string _code;
    readonly string? _input;
    readonly ITypedDocument? _typed;

    /// <summary>True when the call was refused; the result then carries <c>isError</c>.</summary>
    public bool Refused { get; }

    ToolAnswer(bool refused, string? document, string? message, bool json, OrderStamp? epoch, bool epochLine = false,
               string code = ErrorCodes.Refused, string? input = null, ITypedDocument? typed = null)
        => (Refused, _document, _message, _json, _epoch, _epochLine, _code, _input, _typed)
         = (refused, document, message, json, epoch, epochLine, code, input, typed);

    /// <summary>The call's answer.</summary>
    public static ToolAnswer Served(string document) => new(false, document, null, false, null);

    /// <summary>An outcome's document, refused when it did not succeed.</summary>
    public static ToolAnswer Outcome(bool succeeded, string document) => new(!succeeded, document, null, false, null);

    /// <summary>A typed answer (D1), written by its document when <see cref="Guard"/> renders it, the order's note in its notes.</summary>
    public static ToolAnswer Typed(ITypedDocument document) => new(!document.Ok, null, null, true, null, typed: document);

    /// <summary>A coded error (D5), JSON on every transport: a moved tool's refusal.</summary>
    public static ToolAnswer Error(string code, string text, string? input = null, OrderStamp? epoch = null)
        => new(true, null, text, true, epoch, code: code, input: input);

    /// <summary>A whole-call refusal rendered per transport: text keeps the message as written, json is the D5 error
    /// with the <see cref="Wire.RefusalPrefix"/> stripped and the code <see cref="ErrorCodes.Refused"/>; epoch null writes <c>epoch:null</c>.
    /// <paramref name="epochLine"/> also stamps the text, on its own line, as the lanes that say so do.</summary>
    public static ToolAnswer Refusal(bool json, string message, OrderStamp? epoch = null, bool epochLine = false)
        => new(true, null, message, json, epoch, epochLine);

    /// <summary>A refusal that is text unless the call asked for JSON: a tool with no format=, the format= error itself
    /// (ruling #7), the config prompt on records, check and skse, the tool-path prompt, the Guard's own.</summary>
    public static ToolAnswer Refusal(string message, string code = ErrorCodes.Refused)
        => new(true, null, message, false, null, code: code);

    /// <summary>The text the call returns, and whether <paramref name="lead"/> went inside it; only <see cref="Guard"/>
    /// renders. <paramref name="json"/> says the call answers JSON (a moved tool, or format=json), so a text refusal
    /// comes back as the D5 error.</summary>
    internal (string Text, bool Led) Render(bool json, IReadOnlyList<Note> lead)
    {
        if (_typed is not null) return (_typed.Render(lead), true);
        if (_document is not null) return (_document, false);
        if (!_json && !json) return (_epochLine ? _message + Wire.EpochLine(_epoch) : _message!, false);
        var code = _code == ErrorCodes.Refused && _message == LoadOrderService.NotConfiguredText ? ErrorCodes.Mo2NotConfigured : _code;
        return (ErrorAnswer.Render(code, _message!, _input, _epoch, lead), true);
    }
}
