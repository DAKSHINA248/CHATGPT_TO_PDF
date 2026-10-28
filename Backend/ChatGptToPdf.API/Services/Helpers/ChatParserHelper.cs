using System.Text.Json;
using System.Text.RegularExpressions;
using ChatGptToPdf.API.Models.Enums;
using HtmlAgilityPack;

namespace ChatGptToPdf.API.Services.Helpers
{
    public class ChatMessage
    {
        public SenderType SenderType { get; set; }
        public string Content { get; set; } = string.Empty;
        public DateTime? Timestamp { get; set; }
        public string? MessageId { get; set; }
    }

    public static class ChatParserHelper
    {
        private static readonly Regex StreamControllerRegex = new(
            @"streamController\.enqueue\(",
            RegexOptions.Compiled);

        private static readonly Regex NextDataRegex = new(
            @"<script\s+id=""__NEXT_DATA__""[^>]*>([\s\S]*?)<\/script>",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex ScriptTagsRegex = new(
            @"<script[^>]*>([\s\S]*?)<\/script>",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex ChatGptLayoutTagRegex = new(
            @"<\/?(box|text)\b[^>]*>",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        /// <summary>
        /// Parses ChatGPT/Gemini share API JSON, share-page HTML, or reader Markdown.
        /// </summary>
        public static List<ChatMessage> ParseMessages(string content, Action<string, Exception>? onParseError = null)
        {
            if (string.IsNullOrWhiteSpace(content))
            {
                return new List<ChatMessage>();
            }

            var trimmed = content.TrimStart();

            // 1. Direct JSON (API response or raw JSON dump)
            if (trimmed.StartsWith('{') || trimmed.StartsWith('['))
            {
                try
                {
                    var jsonMessages = ParseFromJson(trimmed);
                    if (jsonMessages.Count > 0)
                    {
                        return jsonMessages;
                    }
                }
                catch (JsonException)
                {
                    // Fall through
                }
            }

            // 2. Modern ChatGPT share HTML (React Router / Remix Turbo-Stream)
            var turboStreamMessages = ParseFromTurboStream(content, onParseError);
            if (turboStreamMessages.Count > 0)
            {
                return CollapseStreamingReplays(turboStreamMessages);
            }

            // 3. __NEXT_DATA__ script tag in HTML
            var nextDataMessages = ParseFromNextData(content);
            if (nextDataMessages.Count > 0)
            {
                return CollapseStreamingReplays(nextDataMessages);
            }

            // 4. Any embedded JSON in script tags containing mapping/messages/linear_conversation
            var scriptJsonMessages = ParseFromScriptTags(content);
            if (scriptJsonMessages.Count > 0)
            {
                return CollapseStreamingReplays(scriptJsonMessages);
            }

            // 5. HTML DOM parsing (legacy data attributes or rendered turns)
            var htmlMessages = ParseFromHtml(content);
            if (htmlMessages.Count > 0)
            {
                return htmlMessages;
            }

            // 6. Reader Markdown parsing fallback
            return ParseFromMarkdown(content);
        }

        #region Turbo-Stream / React Router v7 / Remix Decoder

        public static List<ChatMessage> ParseFromTurboStream(string html, Action<string, Exception>? onParseError = null)
        {
            var matches = StreamControllerRegex.Matches(html);
            if (matches.Count == 0)
            {
                return new List<ChatMessage>();
            }

            foreach (Match match in matches)
            {
                var startIdx = match.Index + match.Length;
                while (startIdx < html.Length && char.IsWhiteSpace(html[startIdx]))
                {
                    startIdx++;
                }

                if (startIdx >= html.Length) continue;

                string? rawJson = null;

                if (html[startIdx] == '"')
                {
                    // Escaped JSON string argument
                    rawJson = ExtractJsStringLiteral(html, startIdx);
                }
                else if (html[startIdx] == '[')
                {
                    // Direct JSON array argument
                    rawJson = ExtractMatchingBracket(html, startIdx, '[', ']');
                }

                if (string.IsNullOrWhiteSpace(rawJson)) continue;

                try
                {
                    // If rawJson is a JSON-encoded string literal, decode it to string first
                    string payloadString;
                    if (rawJson.StartsWith('"'))
                    {
                        payloadString = JsonSerializer.Deserialize<string>(rawJson) ?? string.Empty;
                    }
                    else
                    {
                        payloadString = rawJson;
                    }

                    if (string.IsNullOrWhiteSpace(payloadString)) continue;

                    using var doc = JsonDocument.Parse(payloadString);
                    if (doc.RootElement.ValueKind != JsonValueKind.Array) continue;

                    var messages = DecodeTurboStreamArray(doc.RootElement);
                    if (messages.Count > 0)
                    {
                        return messages;
                    }
                }
                catch (Exception ex)
                {
                    // Try the next payload, but never fail silently: a decoding regression
                    // would otherwise look like an empty conversation.
                    onParseError?.Invoke("Failed to decode a ChatGPT turbo-stream payload", ex);
                }
            }

            return new List<ChatMessage>();
        }

        private static List<ChatMessage> DecodeTurboStreamArray(JsonElement rootArray)
        {
            var items = rootArray.EnumerateArray().ToArray();
            if (items.Length == 0) return new List<ChatMessage>();

            var decoder = new TurboStreamDecoder(items);
            return decoder.ExtractMessages();
        }

        private sealed class TurboStreamDecoder
        {
            private readonly JsonElement[] _items;

            public TurboStreamDecoder(JsonElement[] items)
            {
                _items = items;
            }

            public List<ChatMessage> ExtractMessages()
            {
                // 1. Check for linear_conversation across objects
                for (int i = 0; i < _items.Length; i++)
                {
                    if (_items[i].ValueKind != JsonValueKind.Object) continue;

                    var linearIdx = GetPropertyRef(i, "linear_conversation");
                    if (linearIdx.HasValue && linearIdx.Value >= 0 && linearIdx.Value < _items.Length)
                    {
                        var linearNodeRefs = GetArrayRefs(linearIdx.Value);
                        if (linearNodeRefs.Count > 0)
                        {
                            var list = new List<ChatMessage>();
                            foreach (var nodeRef in linearNodeRefs)
                            {
                                var msg = ParseMessageNode(nodeRef);
                                if (msg != null && (msg.SenderType == SenderType.User || msg.SenderType == SenderType.Assistant) && !string.IsNullOrWhiteSpace(msg.Content))
                                {
                                    list.Add(msg);
                                }
                            }

                            if (list.Count > 0)
                            {
                                return list;
                            }
                        }
                    }
                }

                // 2. Check for mapping dictionary with current_node
                for (int i = 0; i < _items.Length; i++)
                {
                    if (_items[i].ValueKind != JsonValueKind.Object) continue;

                    var mappingIdx = GetPropertyRef(i, "mapping");
                    if (mappingIdx.HasValue && mappingIdx.Value >= 0 && mappingIdx.Value < _items.Length)
                    {
                        var mappingObj = _items[mappingIdx.Value];
                        if (mappingObj.ValueKind == JsonValueKind.Object)
                        {
                            var currentNodeId = GetString(GetPropertyRef(i, "current_node") ?? -1)
                                                ?? GetString(GetPropertyRef(i, "highlighted_message_id") ?? -1);

                            var list = ParseMappingNodes(mappingIdx.Value, currentNodeId);
                            if (list.Count > 0)
                            {
                                return list;
                            }
                        }
                    }
                }

                // 3. Direct scan for all message nodes
                var scannedMessages = new List<(int Index, ChatMessage Message)>();
                for (int i = 0; i < _items.Length; i++)
                {
                    if (_items[i].ValueKind != JsonValueKind.Object) continue;

                    var msg = ParseMessageNode(i);
                    if (msg != null && (msg.SenderType == SenderType.User || msg.SenderType == SenderType.Assistant) && !string.IsNullOrWhiteSpace(msg.Content))
                    {
                        scannedMessages.Add((i, msg));
                    }
                }

                if (scannedMessages.Count > 0)
                {
                    // Deduplicate by message id or content
                    var result = new List<ChatMessage>();
                    var seen = new HashSet<string>();

                    foreach (var (_, msg) in scannedMessages)
                    {
                        var key = !string.IsNullOrEmpty(msg.MessageId)
                            ? msg.MessageId
                            : $"{msg.SenderType}:{msg.Content.GetHashCode()}";

                        if (seen.Add(key))
                        {
                            result.Add(msg);
                        }
                    }

                    return result;
                }

                return new List<ChatMessage>();
            }

            private List<ChatMessage> ParseMappingNodes(int mappingObjIdx, string? currentNodeId)
            {
                var mappingObj = _items[mappingObjIdx];
                var nodeMap = new Dictionary<string, int>(); // Node UUID -> node object index in _items

                foreach (var prop in mappingObj.EnumerateObject())
                {
                    var key = ResolveKeyName(prop.Name);
                    if (string.IsNullOrEmpty(key)) continue;

                    if (prop.Value.ValueKind == JsonValueKind.Number && prop.Value.TryGetInt32(out var nodeIdx))
                    {
                        nodeMap[key] = nodeIdx;
                    }
                }

                var orderedIds = new List<string>();

                // Backtrack from current_node if available
                if (!string.IsNullOrEmpty(currentNodeId) && nodeMap.ContainsKey(currentNodeId))
                {
                    var curr = currentNodeId;
                    var visited = new HashSet<string>();

                    while (!string.IsNullOrEmpty(curr) && nodeMap.TryGetValue(curr, out var nodeIdx) && visited.Add(curr))
                    {
                        orderedIds.Add(curr);

                        var parentRef = GetPropertyRef(nodeIdx, "parent");
                        var parentId = parentRef.HasValue ? GetString(parentRef.Value) : null;

                        if (string.IsNullOrEmpty(parentId) || !nodeMap.ContainsKey(parentId))
                        {
                            break;
                        }

                        curr = parentId;
                    }

                    orderedIds.Reverse();
                }

                if (orderedIds.Count == 0)
                {
                    orderedIds = nodeMap.Keys.ToList();
                }

                var messages = new List<ChatMessage>();
                foreach (var id in orderedIds)
                {
                    if (!nodeMap.TryGetValue(id, out var nodeIdx)) continue;

                    var msg = ParseMessageNode(nodeIdx);
                    if (msg != null && (msg.SenderType == SenderType.User || msg.SenderType == SenderType.Assistant) && !string.IsNullOrWhiteSpace(msg.Content))
                    {
                        messages.Add(msg);
                    }
                }

                return messages;
            }

            private ChatMessage? ParseMessageNode(int nodeIdx)
            {
                if (nodeIdx < 0 || nodeIdx >= _items.Length || _items[nodeIdx].ValueKind != JsonValueKind.Object)
                {
                    return null;
                }

                var msgIdx = GetPropertyRef(nodeIdx, "message") ?? nodeIdx;
                if (msgIdx < 0 || msgIdx >= _items.Length || _items[msgIdx].ValueKind != JsonValueKind.Object)
                {
                    return null;
                }

                // Determine Role
                var authorIdx = GetPropertyRef(msgIdx, "author");
                string? role = null;
                if (authorIdx.HasValue && authorIdx.Value >= 0 && authorIdx.Value < _items.Length)
                {
                    var roleIdx = GetPropertyRef(authorIdx.Value, "role");
                    role = roleIdx.HasValue ? GetString(roleIdx.Value) : null;
                }

                if (string.IsNullOrEmpty(role))
                {
                    var directRoleIdx = GetPropertyRef(msgIdx, "role");
                    role = directRoleIdx.HasValue ? GetString(directRoleIdx.Value) : null;
                }

                if (string.IsNullOrEmpty(role))
                {
                    return null;
                }

                var senderType = role.ToLowerInvariant() switch
                {
                    "user" or "human" => SenderType.User,
                    "assistant" or "ai" or "bot" => SenderType.Assistant,
                    _ => SenderType.System
                };

                // Determine Content
                var contentIdx = GetPropertyRef(msgIdx, "content");
                var textParts = new List<string>();

                if (contentIdx.HasValue && contentIdx.Value >= 0 && contentIdx.Value < _items.Length)
                {
                    var contentObj = _items[contentIdx.Value];
                    if (contentObj.ValueKind == JsonValueKind.Object)
                    {
                        var partsIdx = GetPropertyRef(contentIdx.Value, "parts");
                        if (partsIdx.HasValue && partsIdx.Value >= 0 && partsIdx.Value < _items.Length)
                        {
                            var partsArray = _items[partsIdx.Value];
                            if (partsArray.ValueKind == JsonValueKind.Array)
                            {
                                foreach (var partElem in partsArray.EnumerateArray())
                                {
                                    if (partElem.ValueKind == JsonValueKind.Number && partElem.TryGetInt32(out var partRef))
                                    {
                                        var partStr = GetString(partRef);
                                        if (!string.IsNullOrWhiteSpace(partStr))
                                        {
                                            textParts.Add(partStr);
                                        }
                                        else if (partRef >= 0 && partRef < _items.Length && _items[partRef].ValueKind == JsonValueKind.Object)
                                        {
                                            var textRef = GetPropertyRef(partRef, "text") ?? GetPropertyRef(partRef, "content");
                                            if (textRef.HasValue)
                                            {
                                                var t = GetString(textRef.Value);
                                                if (!string.IsNullOrWhiteSpace(t)) textParts.Add(t);
                                            }
                                        }
                                    }
                                    else if (partElem.ValueKind == JsonValueKind.String)
                                    {
                                        var s = partElem.GetString();
                                        if (!string.IsNullOrWhiteSpace(s)) textParts.Add(s);
                                    }
                                }
                            }
                        }

                        var textPropIdx = GetPropertyRef(contentIdx.Value, "text");
                        if (textPropIdx.HasValue)
                        {
                            var t = GetString(textPropIdx.Value);
                            if (!string.IsNullOrWhiteSpace(t)) textParts.Add(t);
                        }
                    }
                    else if (contentObj.ValueKind == JsonValueKind.String)
                    {
                        var s = contentObj.GetString();
                        if (!string.IsNullOrWhiteSpace(s)) textParts.Add(s);
                    }
                }

                var fullContent = string.Join("\n", textParts).Trim();
                if (string.IsNullOrWhiteSpace(fullContent))
                {
                    return null;
                }

                // Resolve DIL component images (AsyncImage) to real image URLs so the
                // PDF renderer can embed the actual images instead of the declaration.
                fullContent = EnrichContentWithImages(msgIdx, fullContent);

                // Determine Timestamp
                DateTime? timestamp = null;
                var timeIdx = GetPropertyRef(msgIdx, "create_time") ?? GetPropertyRef(msgIdx, "timestamp");
                if (timeIdx.HasValue && timeIdx.Value >= 0 && timeIdx.Value < _items.Length)
                {
                    timestamp = ParseTimestampElement(_items[timeIdx.Value]);
                }

                // Determine Message ID
                var idIdx = GetPropertyRef(msgIdx, "id");
                var messageId = idIdx.HasValue ? GetString(idIdx.Value) : null;

                return new ChatMessage
                {
                    SenderType = senderType,
                    Content = fullContent,
                    Timestamp = timestamp ?? DateTime.UtcNow,
                    MessageId = messageId
                };
            }

            public int? GetPropertyRef(int objIndex, string propertyName)
            {
                if (objIndex < 0 || objIndex >= _items.Length || _items[objIndex].ValueKind != JsonValueKind.Object)
                {
                    return null;
                }

                foreach (var prop in _items[objIndex].EnumerateObject())
                {
                    var key = ResolveKeyName(prop.Name);
                    if (string.Equals(key, propertyName, StringComparison.OrdinalIgnoreCase))
                    {
                        if (prop.Value.ValueKind == JsonValueKind.Number && prop.Value.TryGetInt32(out var refIdx))
                        {
                            return refIdx;
                        }
                    }
                }

                return null;
            }

            public string? GetString(int index)
            {
                if (index < 0 || index >= _items.Length) return null;

                var item = _items[index];
                return item.ValueKind switch
                {
                    JsonValueKind.String => item.GetString(),
                    JsonValueKind.Number => item.ToString(),
                    _ => null
                };
            }

            public List<int> GetArrayRefs(int arrayIndex)
            {
                var list = new List<int>();
                if (arrayIndex < 0 || arrayIndex >= _items.Length || _items[arrayIndex].ValueKind != JsonValueKind.Array)
                {
                    return list;
                }

                foreach (var elem in _items[arrayIndex].EnumerateArray())
                {
                    if (elem.ValueKind == JsonValueKind.Number && elem.TryGetInt32(out var refIdx))
                    {
                        list.Add(refIdx);
                    }
                }

                return list;
            }

            /// <summary>
            /// Reads a flattened string map (for example model_dil_v2.constants) from the turbo payload.
            /// </summary>
            private Dictionary<string, string?> ReadRefStringMap(int? objectIndex)
            {
                var result = new Dictionary<string, string?>(StringComparer.Ordinal);
                if (!objectIndex.HasValue || objectIndex.Value < 0 || objectIndex.Value >= _items.Length ||
                    _items[objectIndex.Value].ValueKind != JsonValueKind.Object)
                {
                    return result;
                }

                foreach (var prop in _items[objectIndex.Value].EnumerateObject())
                {
                    var key = ResolveKeyName(prop.Name) ?? prop.Name;
                    if (prop.Value.ValueKind == JsonValueKind.Number && prop.Value.TryGetInt32(out var valueRef))
                    {
                        result[key] = GetString(valueRef);
                    }
                    else if (prop.Value.ValueKind == JsonValueKind.String)
                    {
                        result[key] = prop.Value.GetString();
                    }
                }

                return result;
            }

            /// <summary>
            /// Reads appData.opGenui.componentResults and maps each resolution id to a usable image URL.
            /// </summary>
            private Dictionary<string, string> ReadResolvedComponentImages(int? appDataIndex)
            {
                var result = new Dictionary<string, string>(StringComparer.Ordinal);
                if (!appDataIndex.HasValue) return result;

                var opGenuiIndex = GetPropertyRef(appDataIndex.Value, "opGenui");
                if (!opGenuiIndex.HasValue) return result;

                var componentResultsIndex = GetPropertyRef(opGenuiIndex.Value, "componentResults");
                if (!componentResultsIndex.HasValue ||
                    componentResultsIndex.Value < 0 ||
                    componentResultsIndex.Value >= _items.Length ||
                    _items[componentResultsIndex.Value].ValueKind != JsonValueKind.Object)
                {
                    return result;
                }

                foreach (var prop in _items[componentResultsIndex.Value].EnumerateObject())
                {
                    var resolutionId = ResolveKeyName(prop.Name) ?? prop.Name;
                    if (prop.Value.ValueKind != JsonValueKind.Number || !prop.Value.TryGetInt32(out var resultIndex))
                    {
                        continue;
                    }

                    var url = FindImageUrl(resultIndex);
                    if (!string.IsNullOrWhiteSpace(url))
                    {
                        result[resolutionId] = url!;
                    }
                }

                return result;
            }

            /// <summary>
            /// Reads one component result state and returns the most usable image URL it carries.
            /// </summary>
            private string? FindImageUrl(int componentResultIndex)
            {
                if (componentResultIndex < 0 || componentResultIndex >= _items.Length ||
                    _items[componentResultIndex].ValueKind != JsonValueKind.Object)
                {
                    return null;
                }

                var stateIndex = GetPropertyRef(componentResultIndex, "state");
                if (!stateIndex.HasValue) return null;

                var imagesIndex = GetPropertyRef(stateIndex.Value, "images");
                if (!imagesIndex.HasValue) return null;

                foreach (var imageRef in GetArrayRefs(imagesIndex.Value))
                {
                    foreach (var propertyName in new[] { "content_url", "thumbnail_url", "original_content_url" })
                    {
                        var urlIndex = GetPropertyRef(imageRef, propertyName);
                        if (!urlIndex.HasValue) continue;

                        var url = GetString(urlIndex.Value);
                        if (!string.IsNullOrWhiteSpace(url) && url!.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                        {
                            return url;
                        }
                    }
                }

                return null;
            }

            /// <summary>
            /// Injects resolveable image sources into an AsyncImage-bearing message, using the
            /// DIL code (query -> constants key), the constants map (key -> resolution id) and
            /// the resolved component state (resolution id -> image URL).
            /// </summary>
            private string EnrichContentWithImages(int messageIndex, string content)
            {
                if (content.IndexOf("<AsyncImage", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    return content;
                }

                var metadataIndex = GetPropertyRef(messageIndex, "metadata");
                if (!metadataIndex.HasValue) return content;

                var dilIndex = GetPropertyRef(metadataIndex.Value, "model_dil_v2");
                if (!dilIndex.HasValue) return content;

                var resolved = ReadResolvedComponentImages(GetPropertyRef(dilIndex.Value, "appData"));
                if (resolved.Count == 0) return content;

                var constants = ReadRefStringMap(GetPropertyRef(dilIndex.Value, "constants"));
                var codeIndex = GetPropertyRef(dilIndex.Value, "code");
                var code = codeIndex.HasValue ? GetString(codeIndex.Value) : null;

                var map = ChatGptContentParser.BuildAsyncImageUrlMap(code, constants, resolved);

                return map.Count == 0 ? content : ChatGptContentParser.InjectImageSources(content, map);
            }

            private string? ResolveKeyName(string propName)
            {
                if (propName.StartsWith('_') && int.TryParse(propName.Substring(1), out var keyIdx))
                {
                    if (keyIdx >= 0 && keyIdx < _items.Length && _items[keyIdx].ValueKind == JsonValueKind.String)
                    {
                        return _items[keyIdx].GetString();
                    }
                }

                return propName;            }

            private static DateTime? ParseTimestampElement(JsonElement element)
            {
                if (element.ValueKind == JsonValueKind.Number)
                {
                    var unix = element.TryGetInt64(out var whole)
                        ? whole
                        : (long)Math.Floor(element.GetDouble());

                    if (unix > 1_000_000_000_000)
                    {
                        unix /= 1000;
                    }

                    if (unix > 0)
                    {
                        return DateTimeOffset.FromUnixTimeSeconds(unix).UtcDateTime;
                    }
                }
                else if (element.ValueKind == JsonValueKind.String &&
                         DateTime.TryParse(element.GetString(), out var parsed))
                {
                    return parsed;
                }

                return null;
            }
        }

        /// <summary>
        /// Collapses ChatGPT streaming replay artifacts. Long assistant answers stream
        /// incrementally and the payload contains several snapshots of the same turn: full
        /// replays, interior slices that start at a section boundary, and suffix fragments
        /// that end at the stream's last position. When the decoder emits each snapshot as a
        /// separate "message" the PDF prints the same answer content over and over. A snapshot
        /// relates to another when the two share a long verbatim run (800+ characters) in
        /// either direction — as a prefix, an interior slice, or a shared ending — which never
        /// occurs between genuinely distinct assistant turns. Collapse keeps the snapshot with
        /// the most content per turn; user turns break the chain.
        /// </summary>
        public static List<ChatMessage> CollapseStreamingReplays(List<ChatMessage> messages)
        {
            if (messages.Count < 2) return messages;

            var result = new List<ChatMessage>(messages.Count);
            foreach (var message in messages)
            {
                if (result.Count == 0 ||
                    message.SenderType != SenderType.Assistant)
                {
                    result.Add(message);
                    continue;
                }

                // A replayed snapshot belongs to the same streamed turn. The stream emits
                // successively fuller snapshots of the whole turn AND interior slices that
                // start mid-turn at a section boundary, so duplicates are not necessarily
                // adjacent: scan the entire current assistant chain (up to the last user
                // message) for replay relationships in either direction.
                var fragmentOfKept = false;
                for (var i = result.Count - 1; i >= 0 && result[i].SenderType == SenderType.Assistant; i--)
                {
                    var kept = result[i];
                    if (!IsStreamingReplay(kept.Content!, message.Content!)) continue;

                    if ((message.Content?.Length ?? 0) >= (kept.Content?.Length ?? 0))
                    {
                        // The newer snapshot carries as much of the turn as this kept entry:
                        // the kept entry is a truncated emission or an interior slice.
                        result.RemoveAt(i);
                    }
                    else
                    {
                        // The kept snapshot is fuller: this message only replays part of it.
                        fragmentOfKept = true;
                        break;
                    }
                }

                if (!fragmentOfKept)
                {
                    result.Add(message);
                }
            }

            return result;
        }

        private static bool IsStreamingReplay(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
            if (string.Equals(a, b, StringComparison.Ordinal)) return true;

            // Replay evidence, in either direction. Streamed snapshots embed their
            // predecessor verbatim — as a prefix or at an interior offset — while decoder
            // artifacts may also emit only the *tail* of the turn (a suffix fragment with
            // a long shared run-in with the full snapshot's ending). A verbatim run of
            // hundreds of characters never occurs between genuinely distinct assistant
            // turns (a heading or phrase may repeat; 800 characters in sequence will not),
            // so the long-probe check is safe in both directions.
            return SharesLongVerbatimRun(a, b);
        }

        /// <summary>
        /// True when the two texts replay one another: the shorter's content mostly reappears
        /// verbatim inside the longer. Interior slices and re-rendered snapshots can differ in
        /// small leading/trailing details, so exact containment is too strict while a short
        /// probe is too loose. Sampling 64-character blocks across the shorter text strikes
        /// the balance: a genuine replay shares nearly every block; distinct turns share few.
        /// </summary>
        private static bool SharesLongVerbatimRun(string a, string b)
        {
            var (shorter, longer) = a.Length <= b.Length ? (a, b) : (b, a);
            if (shorter.Length < 400) return false; // too short to conclude a replay

            const int block = 64;
            const int stride = 512;

            var sampled = 0;
            var found = 0;
            for (var start = 0; start + block <= shorter.Length; start += stride)
            {
                sampled++;
                if (longer.Contains(shorter.Substring(start, block), StringComparison.Ordinal))
                {
                    found++;
                }
            }

            // The tail is a legal sampling point for streaming snapshots that end at the
            // same stream position.
            if (sampled > 0)
            {
                sampled++;
                if (longer.Contains(shorter[^block..], StringComparison.Ordinal))
                {
                    found++;
                }
            }

            return sampled > 0 && found >= sampled * 0.6;
        }

        private static string? ExtractJsStringLiteral(string text, int startIndex)
        {
            if (startIndex >= text.Length || text[startIndex] != '"') return null;

            bool isEscaped = false;
            for (int i = startIndex + 1; i < text.Length; i++)
            {
                var c = text[i];
                if (isEscaped)
                {
                    isEscaped = false;
                    continue;
                }

                if (c == '\\')
                {
                    isEscaped = true;
                    continue;
                }

                if (c == '"')
                {
                    return text.Substring(startIndex, i - startIndex + 1);
                }
            }

            return null;
        }

        private static string? ExtractMatchingBracket(string text, int startIndex, char openBracket, char closeBracket)
        {
            if (startIndex >= text.Length || text[startIndex] != openBracket) return null;

            int depth = 0;
            bool inString = false;
            bool isEscaped = false;

            for (int i = startIndex; i < text.Length; i++)
            {
                var c = text[i];

                if (isEscaped)
                {
                    isEscaped = false;
                    continue;
                }

                if (c == '\\')
                {
                    isEscaped = true;
                    continue;
                }

                if (c == '"')
                {
                    inString = !inString;
                    continue;
                }

                if (!inString)
                {
                    if (c == openBracket) depth++;
                    else if (c == closeBracket)
                    {
                        depth--;
                        if (depth == 0)
                        {
                            return text.Substring(startIndex, i - startIndex + 1);
                        }
                    }
                }
            }

            return null;
        }

        #endregion

        #region Standard JSON and Embedded Script Parsers

        private static List<ChatMessage> ParseFromNextData(string html)
        {
            var match = NextDataRegex.Match(html);
            if (!match.Success) return new List<ChatMessage>();

            try
            {
                var json = match.Groups[1].Value.Trim();
                return ParseFromJson(json);
            }
            catch
            {
                return new List<ChatMessage>();
            }
        }

        private static List<ChatMessage> ParseFromScriptTags(string html)
        {
            var matches = ScriptTagsRegex.Matches(html);
            foreach (Match match in matches)
            {
                var scriptContent = match.Groups[1].Value.Trim();
                if (string.IsNullOrWhiteSpace(scriptContent)) continue;

                // Check if this script contains conversation keywords
                if (scriptContent.Contains("\"linear_conversation\"") ||
                    scriptContent.Contains("\"mapping\"") ||
                    scriptContent.Contains("\"messages\""))
                {
                    // Try parsing whole script as JSON
                    if (scriptContent.StartsWith('{') || scriptContent.StartsWith('['))
                    {
                        try
                        {
                            var list = ParseFromJson(scriptContent);
                            if (list.Count > 0) return list;
                        }
                        catch { }
                    }

                    // Try extracting JSON object substring
                    var openBrace = scriptContent.IndexOf('{');
                    if (openBrace >= 0)
                    {
                        var jsonCandidate = ExtractMatchingBracket(scriptContent, openBrace, '{', '}');
                        if (!string.IsNullOrEmpty(jsonCandidate))
                        {
                            try
                            {
                                var list = ParseFromJson(jsonCandidate);
                                if (list.Count > 0) return list;
                            }
                            catch { }
                        }
                    }
                }
            }

            return new List<ChatMessage>();
        }

        public static List<ChatMessage> ParseFromJson(string jsonData)
        {
            using var document = JsonDocument.Parse(jsonData);
            var root = document.RootElement;
            return ParseFromJsonElement(root);
        }

        private static List<ChatMessage> ParseFromJsonElement(JsonElement root)
        {
            var messages = new List<ChatMessage>();

            // Traverse down common wrapper envelopes (props.pageProps, serverResponse, etc.)
            var candidate = root;
            if (candidate.ValueKind == JsonValueKind.Object)
            {
                if (candidate.TryGetProperty("props", out var props) &&
                    props.TryGetProperty("pageProps", out var pageProps))
                {
                    candidate = pageProps;
                }

                if (candidate.TryGetProperty("serverResponse", out var serverResponse) &&
                    serverResponse.TryGetProperty("data", out var serverData))
                {
                    candidate = serverData;
                }
                else if (candidate.TryGetProperty("data", out var directData))
                {
                    candidate = directData;
                }
            }

            if (candidate.ValueKind == JsonValueKind.Object &&
                candidate.TryGetProperty("linear_conversation", out var linearElement) &&
                linearElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var node in linearElement.EnumerateArray())
                {
                    if (node.TryGetProperty("message", out var messageData))
                    {
                        messages.Add(ParseJsonMessage(messageData));
                    }
                    else
                    {
                        messages.Add(ParseJsonMessage(node));
                    }
                }
            }
            else if (candidate.ValueKind == JsonValueKind.Object &&
                     candidate.TryGetProperty("mapping", out var mappingElement) &&
                     mappingElement.ValueKind == JsonValueKind.Object)
            {
                messages = ParseFromMapping(candidate, mappingElement);
            }
            else if (candidate.ValueKind == JsonValueKind.Object &&
                     candidate.TryGetProperty("messages", out var messagesElement) &&
                     messagesElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var msg in messagesElement.EnumerateArray())
                {
                    messages.Add(ParseJsonMessage(msg));
                }
            }
            else if (candidate.ValueKind == JsonValueKind.Array)
            {
                foreach (var msg in candidate.EnumerateArray())
                {
                    messages.Add(ParseJsonMessage(msg));
                }
            }

            return KeepVisibleChatMessages(messages);
        }

        private static List<ChatMessage> ParseFromMapping(JsonElement root, JsonElement mappingElement)
        {
            var orderedIds = GetConversationOrder(root, mappingElement);
            var messages = new List<ChatMessage>();

            foreach (var id in orderedIds)
            {
                if (!mappingElement.TryGetProperty(id, out var node))
                {
                    continue;
                }

                if (node.TryGetProperty("message", out var messageData) &&
                    messageData.ValueKind == JsonValueKind.Object)
                {
                    messages.Add(ParseJsonMessage(messageData));
                }
            }

            return messages;
        }

        private static List<string> GetConversationOrder(JsonElement root, JsonElement mappingElement)
        {
            var ordered = new List<string>();

            if (root.TryGetProperty("current_node", out var currentNodeElement) ||
                root.TryGetProperty("highlighted_message_id", out currentNodeElement))
            {
                var currentId = currentNodeElement.GetString();
                var seen = new HashSet<string>();

                while (!string.IsNullOrEmpty(currentId) && seen.Add(currentId))
                {
                    ordered.Add(currentId);

                    if (!mappingElement.TryGetProperty(currentId, out var node) ||
                        !node.TryGetProperty("parent", out var parentElement) ||
                        parentElement.ValueKind != JsonValueKind.String)
                    {
                        break;
                    }

                    currentId = parentElement.GetString();
                }

                ordered.Reverse();
                if (ordered.Count > 0)
                {
                    return ordered;
                }
            }

            foreach (var property in mappingElement.EnumerateObject())
            {
                ordered.Add(property.Name);
            }

            return ordered;
        }

        /// <summary>
        /// JSON payload counterpart of the turbo-stream image resolution: reads
        /// metadata.model_dil_v2 (code + constants + appData.opGenui.componentResults)
        /// and injects resolved src attributes into AsyncImage tags.
        /// </summary>
        private static string InjectJsonComponentImages(JsonElement messageElement, string content)
        {
            if (string.IsNullOrWhiteSpace(content) ||
                content.IndexOf("<AsyncImage", StringComparison.OrdinalIgnoreCase) < 0)
            {
                return content;
            }

            if (!messageElement.TryGetProperty("metadata", out var metadata) ||
                metadata.ValueKind != JsonValueKind.Object ||
                !metadata.TryGetProperty("model_dil_v2", out var dil) ||
                dil.ValueKind != JsonValueKind.Object)
            {
                return content;
            }

            var constants = new Dictionary<string, string?>(StringComparer.Ordinal);
            if (dil.TryGetProperty("constants", out var constantsElement) &&
                constantsElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in constantsElement.EnumerateObject())
                {
                    constants[prop.Name] = prop.Value.ValueKind switch
                    {
                        JsonValueKind.String => prop.Value.GetString(),
                        JsonValueKind.Number => prop.Value.ToString(),
                        _ => null
                    };
                }
            }

            var resolved = new Dictionary<string, string>(StringComparer.Ordinal);
            if (dil.TryGetProperty("appData", out var appData) && appData.ValueKind == JsonValueKind.Object &&
                appData.TryGetProperty("opGenui", out var opGenui) && opGenui.ValueKind == JsonValueKind.Object &&
                opGenui.TryGetProperty("componentResults", out var componentResults) &&
                componentResults.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in componentResults.EnumerateObject())
                {
                    var url = FindImageUrlInJson(prop.Value);
                    if (!string.IsNullOrWhiteSpace(url))
                    {
                        resolved[prop.Name] = url!;
                    }
                }
            }

            var code = dil.TryGetProperty("code", out var codeElement) &&
                       codeElement.ValueKind == JsonValueKind.String
                ? codeElement.GetString()
                : null;

            var map = ChatGptContentParser.BuildAsyncImageUrlMap(code, constants, resolved);

            return map.Count == 0 ? content : ChatGptContentParser.InjectImageSources(content, map);
        }

        private static string? FindImageUrlInJson(JsonElement componentResult)
        {
            if (componentResult.ValueKind != JsonValueKind.Object) return null;

            if (!componentResult.TryGetProperty("state", out var state) || state.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (!state.TryGetProperty("images", out var images) || images.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            foreach (var image in images.EnumerateArray())
            {
                if (image.ValueKind != JsonValueKind.Object) continue;

                foreach (var name in new[] { "content_url", "thumbnail_url", "original_content_url" })
                {
                    if (image.TryGetProperty(name, out var urlElement) &&
                        urlElement.ValueKind == JsonValueKind.String)
                    {
                        var url = urlElement.GetString();
                        if (!string.IsNullOrWhiteSpace(url)) return url;
                    }
                }
            }

            return null;
        }

        private static ChatMessage ParseJsonMessage(JsonElement element)
        {
            return new ChatMessage
            {
                SenderType = GetSenderType(element),
                Content = InjectJsonComponentImages(element, GetMessageText(element)),
                Timestamp = GetTimestamp(element) ?? DateTime.UtcNow,
                MessageId = GetStringProperty(element, "id")
            };
        }

        private static SenderType GetSenderType(JsonElement element)
        {
            var role = GetStringProperty(element, "role");

            if (string.IsNullOrEmpty(role) &&
                element.TryGetProperty("author", out var authorElement))
            {
                role = authorElement.ValueKind == JsonValueKind.Object
                    ? GetStringProperty(authorElement, "role")
                    : authorElement.GetString();
            }

            return role?.ToLowerInvariant() switch
            {
                "user" or "human" => SenderType.User,
                "assistant" or "ai" or "bot" => SenderType.Assistant,
                _ => SenderType.System
            };
        }

        private static string GetMessageText(JsonElement element)
        {
            if (element.TryGetProperty("content", out var contentElement))
            {
                var text = ExtractContentText(contentElement);
                if (!string.IsNullOrWhiteSpace(text))
                {
                    return text;
                }
            }

            return GetStringProperty(element, "text") ?? string.Empty;
        }

        private static string ExtractContentText(JsonElement contentElement)
        {
            if (contentElement.ValueKind == JsonValueKind.String)
            {
                return contentElement.GetString() ?? string.Empty;
            }

            if (contentElement.ValueKind != JsonValueKind.Object)
            {
                return string.Empty;
            }

            if (contentElement.TryGetProperty("parts", out var partsElement) &&
                partsElement.ValueKind == JsonValueKind.Array)
            {
                var parts = new List<string>();
                foreach (var part in partsElement.EnumerateArray())
                {
                    var partText = ExtractPartText(part);
                    if (!string.IsNullOrWhiteSpace(partText))
                    {
                        parts.Add(partText);
                    }
                }

                return string.Join("\n", parts);
            }

            return GetStringProperty(contentElement, "text") ?? string.Empty;
        }

        private static string ExtractPartText(JsonElement part)
        {
            if (part.ValueKind == JsonValueKind.String)
            {
                return part.GetString() ?? string.Empty;
            }

            if (part.ValueKind != JsonValueKind.Object)
            {
                return string.Empty;
            }

            foreach (var name in new[] { "text", "content", "value" })
            {
                var value = GetStringProperty(part, name);
                if (!string.IsNullOrWhiteSpace(value))
                {
                    return value;
                }
            }

            return string.Empty;
        }

        private static DateTime? GetTimestamp(JsonElement element)
        {
            foreach (var name in new[] { "create_time", "timestamp", "created_at" })
            {
                if (!element.TryGetProperty(name, out var value))
                {
                    continue;
                }

                if (value.ValueKind == JsonValueKind.Number)
                {
                    var unix = value.TryGetInt64(out var whole)
                        ? whole
                        : (long)Math.Floor(element.GetDouble());

                    if (unix > 1_000_000_000_000)
                    {
                        unix /= 1000;
                    }

                    if (unix > 0)
                    {
                        return DateTimeOffset.FromUnixTimeSeconds(unix).UtcDateTime;
                    }
                }

                if (value.ValueKind == JsonValueKind.String &&
                    DateTime.TryParse(value.GetString(), out var parsed))
                {
                    return parsed;
                }
            }

            return null;
        }

        private static string? GetStringProperty(JsonElement element, string name)
        {
            if (!element.TryGetProperty(name, out var value) ||
                value.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            return value.GetString();
        }

        #endregion

        #region DOM and Markdown Parsers

        private static List<ChatMessage> ParseFromHtml(string html)
        {
            var messages = new List<ChatMessage>();

            try
            {
                var document = new HtmlDocument();
                document.LoadHtml(html);

                // Try data-message-author-role
                var nodes = document.DocumentNode.SelectNodes("//*[@data-message-author-role]");
                if (nodes != null)
                {
                    foreach (var node in nodes)
                    {
                        var role = node.GetAttributeValue("data-message-author-role", "system");
                        var content = ConvertHtmlNodeToMarkdown(node).Trim();

                        if (string.IsNullOrWhiteSpace(content))
                        {
                            continue;
                        }

                        messages.Add(new ChatMessage
                        {
                            SenderType = role.ToLowerInvariant() switch
                            {
                                "user" or "human" => SenderType.User,
                                "assistant" or "ai" or "bot" => SenderType.Assistant,
                                _ => SenderType.System
                            },
                            Content = content,
                            Timestamp = DateTime.UtcNow
                        });
                    }
                }

                // Try article / conversation turn elements if none found
                if (messages.Count == 0)
                {
                    var articles = document.DocumentNode.SelectNodes("//article");
                    if (articles != null)
                    {
                        foreach (var article in articles)
                        {
                            var text = ConvertHtmlNodeToMarkdown(article).Trim();
                            if (string.IsNullOrWhiteSpace(text)) continue;

                            var isUser = article.GetAttributeValue("data-testid", "").Contains("user") ||
                                         article.OuterHtml.Contains("User");

                            messages.Add(new ChatMessage
                            {
                                SenderType = isUser ? SenderType.User : SenderType.Assistant,
                                Content = text,
                                Timestamp = DateTime.UtcNow
                            });
                        }
                    }
                }
            }
            catch
            {
                // Fall through to Markdown parsing.
            }

            return KeepVisibleChatMessages(messages);
        }

        public static string ConvertHtmlNodeToMarkdown(HtmlNode node)
        {
            if (node == null) return string.Empty;

            if (node.NodeType == HtmlNodeType.Text)
            {
                return HtmlEntity.DeEntitize(node.InnerText);
            }

            if (node.NodeType != HtmlNodeType.Element)
            {
                return string.Empty;
            }

            var name = node.Name.ToLowerInvariant();

            // Unwanted elements
            if (name is "script" or "style" or "button" or "svg" or "mat-icon")
            {
                return string.Empty;
            }

            // Code blocks (<pre>, <code-block>, or div with code/highlight class)
            if (name is "pre" or "code-block" || (name == "div" && (node.GetAttributeValue("class", "").Contains("code") || node.GetAttributeValue("class", "").Contains("highlight"))))
            {
                var lang = string.Empty;
                var classAttr = node.GetAttributeValue("class", "");
                var codeNode = node.SelectSingleNode(".//code") ?? node;
                var codeClass = codeNode.GetAttributeValue("class", "") + " " + classAttr;
                var match = Regex.Match(codeClass, @"language-([a-zA-Z0-9_-]+)");
                if (match.Success)
                {
                    lang = match.Groups[1].Value;
                }

                var codeText = HtmlEntity.DeEntitize(codeNode.InnerText ?? string.Empty).Trim();
                return $"\n\n```{lang}\n{codeText}\n```\n\n";
            }

            // Inline code
            if (name == "code")
            {
                var inlineText = HtmlEntity.DeEntitize(node.InnerText ?? string.Empty).Trim();
                return string.IsNullOrWhiteSpace(inlineText) ? string.Empty : $" `{inlineText}` ";
            }

            // Headings
            if (name == "h1") return $"\n\n# {GetChildrenMarkdown(node).Trim()}\n\n";
            if (name == "h2") return $"\n\n## {GetChildrenMarkdown(node).Trim()}\n\n";
            if (name is "h3" or "h4" or "h5" or "h6") return $"\n\n### {GetChildrenMarkdown(node).Trim()}\n\n";

            // Blockquotes
            if (name == "blockquote")
            {
                var inner = GetChildrenMarkdown(node).Trim();
                return $"\n\n> {inner.Replace("\n", "\n> ")}\n\n";
            }

            // Lists
            if (name == "ul")
            {
                var items = node.SelectNodes("./li");
                if (items != null)
                {
                    var sb = new System.Text.StringBuilder();
                    sb.Append("\n\n");
                    foreach (var li in items)
                    {
                        sb.AppendLine($"* {GetChildrenMarkdown(li).Trim()}");
                    }
                    sb.Append("\n\n");
                    return sb.ToString();
                }
            }

            if (name == "ol")
            {
                var items = node.SelectNodes("./li");
                if (items != null)
                {
                    var sb = new System.Text.StringBuilder();
                    sb.Append("\n\n");
                    int idx = 1;
                    foreach (var li in items)
                    {
                        sb.AppendLine($"{idx++}. {GetChildrenMarkdown(li).Trim()}");
                    }
                    sb.Append("\n\n");
                    return sb.ToString();
                }
            }

            if (name == "li")
            {
                return $"* {GetChildrenMarkdown(node).Trim()}\n";
            }

            // Inline text styles
            if (name is "strong" or "b")
            {
                var inner = GetChildrenMarkdown(node).Trim();
                return string.IsNullOrWhiteSpace(inner) ? string.Empty : $" **{inner}** ";
            }

            if (name is "em" or "i")
            {
                var inner = GetChildrenMarkdown(node).Trim();
                return string.IsNullOrWhiteSpace(inner) ? string.Empty : $" *{inner}* ";
            }

            if (name == "a")
            {
                var inner = GetChildrenMarkdown(node).Trim();
                var href = node.GetAttributeValue("href", "");
                return string.IsNullOrWhiteSpace(href) ? inner : $"[{inner}]({href})";
            }

            if (name == "hr") return "\n\n---\n\n";
            if (name == "br") return "\n";
            if (name is "p" or "div") return $"\n\n{GetChildrenMarkdown(node).Trim()}\n\n";

            return GetChildrenMarkdown(node);
        }

        private static string GetChildrenMarkdown(HtmlNode parent)
        {
            if (parent == null || !parent.HasChildNodes) return string.Empty;

            var sb = new System.Text.StringBuilder();
            foreach (var child in parent.ChildNodes)
            {
                sb.Append(ConvertHtmlNodeToMarkdown(child));
            }
            return sb.ToString();
        }

        private static List<ChatMessage> ParseFromMarkdown(string markdown)
        {
            var messages = new List<ChatMessage>();
            var matches = Regex.Matches(
                markdown,
                @"^(?:#{1,6}\s*|\*\*)?(You|User|Human|ChatGPT|Assistant|Gemini)(?:\s+said)?(?:\s*:?[ \t]*(?:\*\*)?[ \t]*([^\r\n]*))?\r?\n([\s\S]*?)(?=^(?:#{1,6}\s*|\*\*)?(?:You|User|Human|ChatGPT|Assistant|Gemini)(?:\s+said)?(?:\s*:?[ \t]*(?:\*\*)?[^\r\n]*)?$|\z)",
                RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.Singleline);

            foreach (Match match in matches)
            {
                var sender = match.Groups[1].Value.ToLowerInvariant();
                var inlineContent = match.Groups[2].Value.Trim();
                var blockContent = match.Groups[3].Value.Trim();
                var content = string.IsNullOrWhiteSpace(inlineContent)
                    ? blockContent
                    : string.IsNullOrWhiteSpace(blockContent)
                        ? inlineContent
                        : $"{inlineContent}\n\n{blockContent}";

                if (string.IsNullOrWhiteSpace(content))
                {
                    continue;
                }

                messages.Add(new ChatMessage
                {
                    SenderType = sender is "you" or "user" or "human"
                        ? SenderType.User
                        : SenderType.Assistant,
                    Content = content,
                    Timestamp = DateTime.UtcNow
                });
            }

            return KeepVisibleChatMessages(messages);
        }

        private static List<ChatMessage> KeepVisibleChatMessages(IEnumerable<ChatMessage> messages)
        {
            return messages
                .Where(message =>
                    (message.SenderType == SenderType.User || message.SenderType == SenderType.Assistant) &&
                    !string.IsNullOrWhiteSpace(message.Content))
                .ToList();
        }

        /// <summary>
        /// Converts ChatGPT's text-based layout markup into Markdown-friendly text.
        /// These tags are not standard HTML and otherwise appear literally in PDFs.
        /// </summary>
        public static string NormalizeChatGptLayoutMarkup(string content)
        {
            if (string.IsNullOrWhiteSpace(content) ||
                !ChatGptLayoutTagRegex.IsMatch(content))
            {
                return content;
            }

            var normalized = ChatGptLayoutTagRegex.Replace(content, match =>
            {
                var isClosing = match.Value.StartsWith("</", StringComparison.Ordinal);
                var tagName = match.Groups[1].Value.ToLowerInvariant();

                if (tagName == "text")
                {
                    var isSemibold = Regex.IsMatch(
                        match.Value,
                        @"\bweight\s*=\s*[""'{}]*semibold",
                        RegexOptions.IgnoreCase);
                    if (isSemibold)
                    {
                        return isClosing ? "**" : "**";
                    }

                    return isClosing ? "\n" : "\n";
                }

                return "\n";
            });

            normalized = Regex.Replace(normalized, @"[ \t]+\r?\n", "\n");
            normalized = Regex.Replace(normalized, @"\r?\n[ \t]+", "\n");
            normalized = Regex.Replace(normalized, @"\n{3,}", "\n\n");
            return normalized.Trim();
        }

        public static string FormatMessageForPdf(ChatMessage message)
        {
            var sender = message.SenderType.ToString();
            var content = NormalizeChatGptLayoutMarkup(message.Content);

            if (content.Length > 50000)
            {
                content = content.Substring(0, 50000) + "... (truncated)";
            }

            return $"[{sender}] {content}";
        }

        #endregion
    }
}
