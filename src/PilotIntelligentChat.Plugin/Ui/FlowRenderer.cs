using System.Collections.Generic;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using PilotIntelligentChat.Core.Chat;

namespace PilotIntelligentChat.Plugin.Ui
{
    /// <summary>Превращает разобранную разметку ответа в документ WPF. Документ только читается и выделяется, ссылок и картинок в нём нет.</summary>
    internal static class FlowRenderer
    {
        private static readonly FontFamily Mono = new FontFamily("Consolas");
        private static readonly Brush CodeBackground = new SolidColorBrush(Color.FromArgb(40, 128, 128, 128));

        public static FlowDocument Render(string markdown)
        {
            var document = new FlowDocument { PagePadding = new Thickness(0), LineHeight = double.NaN };
            foreach (var block in MarkdownLite.Parse(markdown))
                document.Blocks.Add(ToParagraph(block));
            if (document.Blocks.Count == 0)
                document.Blocks.Add(new Paragraph());
            return document;
        }

        private static Paragraph ToParagraph(MdBlock block)
        {
            var paragraph = new Paragraph { Margin = new Thickness(0, 0, 0, 6) };
            switch (block.Kind)
            {
                case MdBlockKind.Heading:
                    paragraph.FontWeight = FontWeights.SemiBold;
                    paragraph.FontSize = block.Number <= 1 ? 17 : block.Number == 2 ? 15 : 14;
                    paragraph.Margin = new Thickness(0, 6, 0, 4);
                    AddInlines(paragraph, block.Inlines);
                    break;
                case MdBlockKind.Bullet:
                    paragraph.Margin = new Thickness(14, 0, 0, 2);
                    paragraph.Inlines.Add(new Run("• "));
                    AddInlines(paragraph, block.Inlines);
                    break;
                case MdBlockKind.Numbered:
                    paragraph.Margin = new Thickness(14, 0, 0, 2);
                    paragraph.Inlines.Add(new Run(block.Number + ". "));
                    AddInlines(paragraph, block.Inlines);
                    break;
                case MdBlockKind.Preformatted:
                    paragraph.FontFamily = Mono;
                    paragraph.FontSize = 12;
                    paragraph.Background = CodeBackground;
                    paragraph.Padding = new Thickness(6, 4, 6, 4);
                    var lines = (block.Text ?? "").Split('\n');
                    for (var i = 0; i < lines.Length; i++)
                    {
                        if (i > 0)
                            paragraph.Inlines.Add(new LineBreak());
                        paragraph.Inlines.Add(new Run(lines[i]));
                    }
                    break;
                default:
                    AddInlines(paragraph, block.Inlines);
                    break;
            }
            return paragraph;
        }

        private static void AddInlines(Paragraph paragraph, IEnumerable<MdInline> inlines)
        {
            foreach (var inline in inlines)
            {
                switch (inline.Kind)
                {
                    case MdInlineKind.Bold:
                        paragraph.Inlines.Add(new Run(inline.Text) { FontWeight = FontWeights.Bold });
                        break;
                    case MdInlineKind.Code:
                        paragraph.Inlines.Add(new Run(inline.Text) { FontFamily = Mono, Background = CodeBackground });
                        break;
                    case MdInlineKind.LineBreak:
                        paragraph.Inlines.Add(new LineBreak());
                        break;
                    default:
                        paragraph.Inlines.Add(new Run(inline.Text));
                        break;
                }
            }
        }
    }
}
