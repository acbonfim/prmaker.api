using System.Text;
using System.Text.Json;

namespace Cime.ExecutionAgent;

/// <summary>
/// 0124: o texto da resposta do especialista/Mako enquanto o Claude escreve. Com <c>--include-partial-messages</c> o stream-json
/// traz a chamada da ferramenta <c>prmake_case_reply</c> aos pedaços (<c>input_json_delta</c>); aqui junta o JSON parcial e lê
/// o campo <c>text</c> até onde já chegou — a tela mostra o "digitando". A mensagem gravada no fim substitui o rascunho.
/// </summary>
public sealed class ReplyDraft
{
    private const string ReplyTool = "prmake_case_reply";
    private readonly object _gate = new();
    private readonly StringBuilder _json = new();
    private int? _index;
    private string _text = string.Empty;
    private string _sent = string.Empty;
    private bool _done;
    private bool _doneSent;

    /// <summary>Texto lido até agora (vazio antes de a ferramenta começar a escrever).</summary>
    public string Text { get { lock (_gate) return _text; } }

    /// <summary>Um evento do stream (<c>{"type":"stream_event","event":{...}}</c>); o resto é ignorado.</summary>
    public void OnStreamEvent(JsonElement ev)
    {
        var type = ev.TryGetProperty("type", out var t) ? t.GetString() : null;
        var index = ev.TryGetProperty("index", out var i) && i.TryGetInt32(out var n) ? n : -1;
        lock (_gate)
        {
            switch (type)
            {
                case "content_block_start" when ev.TryGetProperty("content_block", out var block)
                                               && block.TryGetProperty("type", out var bt) && bt.GetString() == "tool_use"
                                               && block.TryGetProperty("name", out var name) && IsReply(name.GetString()):
                    _index = index;
                    _json.Clear();
                    _text = string.Empty;
                    _done = false;
                    _doneSent = false;
                    break;
                case "content_block_delta" when _index == index && ev.TryGetProperty("delta", out var delta)
                                               && delta.TryGetProperty("partial_json", out var part):
                    _json.Append(part.GetString());
                    if (PartialField(_json.ToString(), "text") is { } text) _text = text;
                    break;
                case "content_block_stop" when _index == index:
                    _index = null;
                    _done = true;
                    break;
            }
        }
    }

    /// <summary>O que mandar agora (null = nada novo): o texto acumulado e se a ferramenta terminou de escrever.</summary>
    public (string Text, bool Done)? Next()
    {
        lock (_gate)
        {
            if (_done && !_doneSent && _text.Length > 0)
            {
                _doneSent = true;
                _sent = _text;
                return (_text, true);
            }
            if (_text.Length == 0 || _text == _sent || _doneSent) return null;
            _sent = _text;
            return (_text, false);
        }
    }

    public static bool IsReply(string? tool) =>
        tool is not null && (tool == ReplyTool || tool.EndsWith("__" + ReplyTool, StringComparison.Ordinal));

    /// <summary>
    /// Valor (já decodificado) de um campo string de topo num JSON incompleto — até onde chegou. Null se o campo ainda não
    /// começou. Escape cortado no meio (<c>\</c> ou <c>\u00</c> no fim) fica para o próximo pedaço.
    /// </summary>
    public static string? PartialField(string json, string field)
    {
        var key = $"\"{field}\"";
        var depth = 0;
        var inString = false;
        for (var i = 0; i < json.Length; i++)
        {
            var c = json[i];
            if (inString)
            {
                if (c == '\\') i++;
                else if (c == '"') inString = false;
                continue;
            }
            if (c == '{' || c == '[') { depth++; continue; }
            if (c == '}' || c == ']') { depth--; continue; }
            if (c != '"') continue;
            if (depth == 1 && string.CompareOrdinal(json, i, key, 0, key.Length) == 0)
            {
                var j = i + key.Length;
                while (j < json.Length && char.IsWhiteSpace(json[j])) j++;
                if (j >= json.Length || json[j] != ':') { inString = true; continue; }
                j++;
                while (j < json.Length && char.IsWhiteSpace(json[j])) j++;
                if (j >= json.Length) return null;
                if (json[j] != '"') return null;
                return Decode(json, j + 1);
            }
            inString = true;
        }
        return null;
    }

    private static string Decode(string json, int start)
    {
        var sb = new StringBuilder();
        for (var i = start; i < json.Length; i++)
        {
            var c = json[i];
            if (c == '"') break;
            if (c != '\\') { sb.Append(c); continue; }
            if (i + 1 >= json.Length) break;
            var e = json[++i];
            switch (e)
            {
                case 'n': sb.Append('\n'); break;
                case 't': sb.Append('\t'); break;
                case 'r': sb.Append('\r'); break;
                case 'b': sb.Append('\b'); break;
                case 'f': sb.Append('\f'); break;
                case 'u':
                    if (i + 4 >= json.Length) return sb.ToString();
                    if (int.TryParse(json.AsSpan(i + 1, 4), System.Globalization.NumberStyles.HexNumber, null, out var code)) sb.Append((char)code);
                    i += 4;
                    break;
                default: sb.Append(e); break;
            }
        }
        return sb.ToString();
    }
}
