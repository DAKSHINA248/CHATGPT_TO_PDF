using ChatGptToPdf.API.Services.Helpers;
using Xunit;

namespace ChatGptToPdf.Tests
{
    public class ChatGptContentParserTests
    {
        [Fact]
        public void Parse_BuildsNestedContainerTree()
        {
            const string content =
                "<box gap={3}>\n" +
                "  <row align=\"start\" gap={3}>\n" +
                "    <AsyncImage query=\"python logo\" aspectRatio=\"4:3\" maxWidth=\"112px\" src=\"https://images.openai.com/a.png\"/>\n" +
                "    <box flex=\"1\" gap={1}>**Web Development**\n\nBuild the server-side logic.</box>\n" +
                "  </row>\n" +
                "  <divider color=\"subtle\"/>\n" +
                "</box>";

            var nodes = ChatGptContentParser.Parse(content);

            var box = Assert.Single(nodes);
            Assert.Equal(ContentNodeKind.Element, box.Kind);
            Assert.Equal("box", box.Tag);
            Assert.Equal(2, box.Children.Count);

            var row = box.Children[0];
            Assert.Equal("row", row.Tag);
            Assert.Equal(2, row.Children.Count);

            var image = row.Children[0];
            Assert.Equal("AsyncImage", image.Tag);
            Assert.Equal("https://images.openai.com/a.png", image.GetAttr("src"));
            Assert.Equal("4:3", image.GetAttr("aspectRatio"));

            var textBox = row.Children[1];
            Assert.Equal("box", textBox.Tag);
            Assert.Equal("1", textBox.GetAttr("flex"));
            Assert.Contains(textBox.Children, child => child.Kind == ContentNodeKind.Text);

            Assert.Equal("divider", box.Children[1].Tag);
        }

        [Fact]
        public void Parse_SelfClosingTagDoesNotSwallowFollowingContent()
        {
            const string content =
                "<AsyncImage query=\"logo\" src=\"https://images.openai.com/a.png\"/>\n\n" +
                "Python is a general-purpose language.";

            var nodes = ChatGptContentParser.Parse(content);

            Assert.Equal(2, nodes.Count);
            Assert.Equal("AsyncImage", nodes[0].Tag);
            Assert.Empty(nodes[0].Children);
            Assert.Equal(ContentNodeKind.Text, nodes[1].Kind);
            Assert.Contains("general-purpose", nodes[1].Text);
        }

        [Fact]
        public void Parse_KeepsCodeFencesVerbatim()
        {
            const string content =
                "Here is a component example:\n\n" +
                "```jsx\n" +
                "<AsyncImage query=\"logo\" />\n" +
                "{#if (checked)} <Box>yes</Box> {/if}\n" +
                "```\n\nand the component version follows.";

            var nodes = ChatGptContentParser.Parse(content);

            var codeBlock = Assert.Single(nodes.Where(node => node.Kind == ContentNodeKind.CodeBlock));
            Assert.Equal("jsx", codeBlock.Language);
            Assert.Contains("<AsyncImage query=\"logo\" />", codeBlock.Text);
            Assert.Contains("{#if (checked)}", codeBlock.Text);

            // The fenced sample must not become component nodes.
            Assert.DoesNotContain(
                Walk(nodes),
                node => node.Kind == ContentNodeKind.Element && node.Tag == "AsyncImage");
        }

        [Fact]
        public void Parse_DropsStateDeclarationsAndKeepsConditionalContent()
        {
            const string content =
                "{@body const [checked, setChecked] = DIL.useState(false)}\n" +
                "{@body const [answer, setAnswer] = DIL.useState(\"\")}\n" +
                "{#if (checked)}\n" +
                "  <box>\n" +
                "    {#if (answer === \"A\")}\n" +
                "      <text color=\"success\">Correct!</text>\n" +
                "    {:else}\n" +
                "      <text color=\"danger\">Not quite. The correct answer is A.</text>\n" +
                "    {/if}\n" +
                "    Each print() call displays its text.\n" +
                "  </box>\n" +
                "{/if}";

            var nodes = ChatGptContentParser.Parse(content);
            var all = Walk(nodes).ToList();

            // No directive or state declaration may survive.
            Assert.DoesNotContain(all, node => node.Kind == ContentNodeKind.Text && node.Text.Contains("useState"));
            Assert.DoesNotContain(all, node => node.Kind == ContentNodeKind.Text && node.Text.Contains("{#if"));
            Assert.DoesNotContain(all, node => node.Kind == ContentNodeKind.Text && node.Text.Contains("{@body"));

            // The answer-check conditional becomes a readable static statement.
            var hint = Assert.Single(all.Where(node => node.Kind == ContentNodeKind.AnswerHint));
            Assert.Equal("A", hint.AnswerValue);

            // The surrounding explanation is preserved.
            Assert.Contains(all, node => node.Kind == ContentNodeKind.Text && node.Text.Contains("Each print() call"));
        }

        [Fact]
        public void Parse_ResolvesTernaryContentExpressions()
        {
            const string content =
                "<text color={q1 === \"b\" ? \"success\" : \"danger\"}>Question 1: " +
                "{q1 === \"b\" ? \"Correct!\" : \"The correct answer is Python bytecode.\"}</text>";

            var nodes = ChatGptContentParser.Parse(content);
            var text = string.Concat(Walk(nodes)
                .Where(node => node.Kind == ContentNodeKind.Text)
                .Select(node => node.Text));

            Assert.Contains("Question 1:", text);
            Assert.Contains("The correct answer is Python bytecode.", text);
            Assert.DoesNotContain("q1", text);
            Assert.DoesNotContain("===", text);
        }

        [Fact]
        public void Parse_KeepsUnknownTagsAsLiteralText()
        {
            const string content = "In HTML you would write <div class=\"card\">content</div> to group elements.";

            var nodes = ChatGptContentParser.Parse(content);

            var textNode = Assert.Single(nodes);
            Assert.Equal(ContentNodeKind.Text, textNode.Kind);
            Assert.Contains("<div class=\"card\">", textNode.Text);
        }

        [Fact]
        public void Parse_ReadsQuotedUnquotedAndExpressionAttributes()
        {
            const string content = "<row align=start gap={3} padding=\"4\" border flex=\"1\"><box size=\"44px\"></box></row>";

            var row = Assert.Single(ChatGptContentParser.Parse(content));
            Assert.Equal("start", row.GetAttr("align"));
            Assert.Equal("3", row.GetAttr("gap"));
            Assert.Equal("4", row.GetAttr("padding"));
            Assert.Equal("true", row.GetAttr("border"));
            Assert.Equal("1", row.GetAttr("flex"));

            var box = Assert.Single(row.Children);
            Assert.Equal("44px", box.GetAttr("size"));
        }

        [Fact]
        public void Parse_InlineComponentsAtBlockLevelBecomeInlineItems()
        {
            const string content =
                "Python was created by <Entity value=\"Guido van Rossum\" disambig=\"Creator of the Python programming language\"/> and released in 1991.";

            var nodes = ChatGptContentParser.Parse(content);
            var entity = Assert.Single(nodes.Where(node => node.Kind == ContentNodeKind.Element));

            Assert.True(ChatGptContentParser.IsInlineComponentTag(entity.Tag));

            var item = ChatGptContentParser.ToInlineItem(entity);
            Assert.Equal(InlineComponentKind.Entity, item.Component);
            Assert.Equal("Guido van Rossum", item.GetAttr("value"));
        }

        [Fact]
        public void ParseInlineItems_SplitsComponentsFromSurroundingText()
        {
            const string run = "Read the docs at <Link url=\"https://docs.python.org\" title=\"Python Docs\"/> for details.";

            var items = ChatGptContentParser.ParseInlineItems(run);

            Assert.Equal(3, items.Count);
            Assert.Contains("Read the docs at", items[0].Markdown);
            Assert.Equal(InlineComponentKind.Link, items[1].Component);
            Assert.Equal("https://docs.python.org", items[1].GetAttr("url"));
            Assert.Contains("for details.", items[2].Markdown);
        }

        [Fact]
        public void ContainsComponentMarkup_DistinguishesMarkupFromProse()
        {
            Assert.True(ChatGptContentParser.ContainsComponentMarkup("<row align=\"start\"></row>"));
            Assert.True(ChatGptContentParser.ContainsComponentMarkup("{#if (checked)}x{/if}"));
            Assert.False(ChatGptContentParser.ContainsComponentMarkup("A plain paragraph with a < b and 3 > 2."));
            Assert.False(ChatGptContentParser.ContainsComponentMarkup("Plain markdown with `code` and **bold**."));
        }

        [Fact]
        public void InjectImageSources_AddsSrcOnlyForResolvedQueries()
        {
            const string content =
                "<AsyncImage query=\"python logo\" aspectRatio=\"16:9\" width=\"100%\"/>" +
                "<AsyncImage query=\"unknown subject\"/>";

            var injected = ChatGptContentParser.InjectImageSources(
                content,
                new Dictionary<string, string> { ["python logo"] = "https://images.openai.com/logo.png" });

            Assert.Contains("src=\"https://images.openai.com/logo.png\"", injected);
            Assert.Equal(1, injected.Split("src=").Length - 1);
        }

        [Fact]
        public void BuildAsyncImageUrlMap_ResolvesQueryThroughConstantsAndComponentState()
        {
            const string dilCode =
                "__dil.jsx(AsyncImage, {\"query\":\"python logo\",\"aspectRatio\":\"4:3\",\"__resolutionId\":__dilConstants[\"7\"]});" +
                "__dil.jsx(AsyncImage, {\"query\":\"unresolved\",\"__resolutionId\":__dilConstants[\"9\"]});";

            var constants = new Dictionary<string, string?>
            {
                ["7"] = "a588d0a9-b3f2-5d84-b96a-e7dbc7573701",
                ["9"] = "6bd8c1ac-0000-0000-0000-000000000000"
            };

            var resolved = new Dictionary<string, string>
            {
                ["a588d0a9-b3f2-5d84-b96a-e7dbc7573701"] = "https://images.openai.com/static-rsc-4/logo.png"
            };

            var map = ChatGptContentParser.BuildAsyncImageUrlMap(dilCode, constants, resolved);

            Assert.Equal("https://images.openai.com/static-rsc-4/logo.png", map["python logo"]);
            Assert.False(map.ContainsKey("unresolved"));
        }

        [Fact]
        public void ResolveEmphasis_AppliesBoldToComponentsInsideTheEmphasisPair()
        {
            // The real markup splits **1. <Entity .../>** into a text node, a component and a
            // closing text node. Resolving each node on its own used to print the asterisks.
            var items = ChatGptContentParser.ParseInlineItems(
                "**1. <Entity value=\"Google Colab\" disambig=\"Browser-based Python notebook environment\" />**");

            var runs = ChatGptContentParser.ResolveEmphasis(items);

            Assert.DoesNotContain(runs, run => run.Item.Markdown == null && run.Item.Text.Contains("**"));
            Assert.DoesNotContain(runs, run => run.Item.Markdown != null && run.Item.Markdown.Contains("**"));

            var prefix = runs.First(run => run.Item.Markdown != null && run.Item.Markdown.Contains("1."));
            Assert.True(prefix.Bold);

            var entity = runs.First(run => run.Item.Component == InlineComponentKind.Entity);
            Assert.True(entity.Bold);
            Assert.Equal("Google Colab", entity.Item.GetAttr("value"));
        }

        [Fact]
        public void ResolveEmphasis_LeavesNoMarkersInTheColabItemMarkup()
        {
            const string block =
                "<box gap={3}>\n" +
                "  <row align=\"start\" gap={3}>\n" +
                "    <box flex=\"1\" gap={1}>\n" +
                "      **1. <Entity value=\"Google Colab\" disambig=\"Browser-based Python notebook environment\" />**\n\n" +
                "      <badge color=\"success\">Beginner-friendly</badge>\n\n" +
                "      Runs in your browser, so you can start experimenting without installing Python locally.\n\n" +
                "      <text ><Link url=\"https://colab.research.google.com/\" title=\"Open Google Colab\" /></text>\n" +
                "    </box>\n" +
                "  </row>\n" +
                "</box>";

            var text = string.Join(
                "\n",
                Walk(ChatGptContentParser.Parse(block))
                    .Where(node => node.Kind == ContentNodeKind.Text)
                    .Select(node => node.Text));

            var runs = ChatGptContentParser.ResolveEmphasis(ChatGptContentParser.ParseInlineItems(text));

            Assert.NotEmpty(runs);
            foreach (var run in runs)
            {
                var rendered = run.Item.Markdown ?? run.Item.Text;
                Assert.DoesNotContain("**", rendered);
                Assert.DoesNotContain("<Link", rendered);
            }
        }

        [Fact]
        public void ExpandNestedComponents_UnwrapsComponentHeldByATextWrapper()
        {
            var items = ChatGptContentParser.ParseInlineItems(
                "<text ><Link url=\"https://colab.research.google.com/\" title=\"Open Google Colab\" /></text>");

            var wrapper = Assert.Single(items);
            Assert.Equal(InlineComponentKind.StyledText, wrapper.Component);

            var expanded = ChatGptContentParser.ExpandNestedComponents(wrapper);

            var link = Assert.Single(expanded);
            Assert.Equal(InlineComponentKind.Link, link.Component);
            Assert.Equal("Open Google Colab", link.GetAttr("title"));
        }

        [Fact]
        public void ExpandNestedComponents_KeepsPlainComponentItemsIntact()
        {
            var items = ChatGptContentParser.ParseInlineItems("<Entity value=\"Google Colab\" />");
            var entity = Assert.Single(items);

            var expanded = ChatGptContentParser.ExpandNestedComponents(entity);

            Assert.Same(entity, Assert.Single(expanded));
        }

        private static IEnumerable<ContentNode> Walk(IEnumerable<ContentNode> nodes)
        {
            foreach (var node in nodes)
            {
                yield return node;

                foreach (var child in Walk(node.Children))
                {
                    yield return child;
                }
            }
        }
    }
}
