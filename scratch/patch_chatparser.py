import io

p = 'Backend/ChatGptToPdf.API/Services/Helpers/ChatParserHelper.cs'
s = io.open(p, encoding='utf-8', newline='').read()
NL = "\r\n"


def rep(text, old, new, count=1):
    assert text.count(old) >= 1, "anchor not found: " + old[:80]
    return text.replace(old, new, count)


old = ("                var fullContent = string.Join(\"\\n\", textParts).Trim();" + NL +
       "                if (string.IsNullOrWhiteSpace(fullContent))" + NL +
       "                {" + NL +
       "                    return null;" + NL +
       "                }")
new = (old + NL +
       NL +
       "                // Resolve DIL component images (AsyncImage) to real image URLs so the" + NL +
       "                // PDF renderer can embed the actual images instead of the declaration." + NL +
       "                fullContent = EnrichContentWithImages(msgIdx, fullContent);")
s = rep(s, old, new)

anchor = "            private string? ResolveKeyName(string propName)"

helpers = '''            /// <summary>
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

'''

assert s.count(anchor) == 1
s = s.replace(anchor, helpers.replace("\n", NL) + anchor, 1)

old_json = '''        private static ChatMessage ParseJsonMessage(JsonElement element)
        {
            return new ChatMessage
            {
                SenderType = GetSenderType(element),
                Content = GetMessageText(element),'''.replace("\n", NL)

new_json = '''        private static ChatMessage ParseJsonMessage(JsonElement element)
        {
            return new ChatMessage
            {
                SenderType = GetSenderType(element),
                Content = InjectJsonComponentImages(element, GetMessageText(element)),'''.replace("\n", NL)

s = rep(s, old_json, new_json)

json_helpers = '''        /// <summary>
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

        private static ChatMessage ParseJsonMessage(JsonElement element)'''.replace("\n", NL)

assert s.count("        private static ChatMessage ParseJsonMessage(JsonElement element)") == 1
s = s.replace("        private static ChatMessage ParseJsonMessage(JsonElement element)", json_helpers, 1)

io.open(p, 'w', encoding='utf-8', newline='').write(s)
print('patched ok')
