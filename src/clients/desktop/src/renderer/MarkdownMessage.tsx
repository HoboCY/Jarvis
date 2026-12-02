import { Fragment, type ReactNode } from "react";

export type MarkdownBlock =
  | { kind: "heading"; level: 1 | 2 | 3 | 4; text: string }
  | { kind: "paragraph"; lines: string[] }
  | { kind: "code"; language: string; content: string }
  | { kind: "blockquote"; lines: string[] }
  | { kind: "hr" }
  | { kind: "list"; ordered: boolean; items: Array<{ text: string; checked?: boolean }> }
  | { kind: "table"; headers: string[]; rows: string[][] };

function isHorizontalRule(line: string): boolean {
  return /^(?:[-*_]\s*){3,}$/.test(line.trim());
}

function isTableSeparator(line: string): boolean {
  const trimmed = line.trim();
  if (!trimmed.includes("|")) {
    return false;
  }
  const cells = splitTableRow(trimmed);
  return cells.length > 0 && cells.every(cell => /^:?-{3,}:?$/.test(cell.trim()));
}

function splitTableRow(line: string): string[] {
  let trimmed = line.trim();
  if (trimmed.startsWith("|")) {
    trimmed = trimmed.slice(1);
  }
  if (trimmed.endsWith("|")) {
    trimmed = trimmed.slice(0, -1);
  }
  return trimmed.split("|").map(cell => cell.trim());
}

function parseListItem(line: string): { ordered: boolean; text: string; checked?: boolean } | null {
  const unordered = line.match(/^\s*[-*+]\s+(.*)$/);
  if (unordered) {
    const raw = unordered[1] ?? "";
    const task = raw.match(/^\[([ xX])\]\s+(.*)$/);
    if (task) {
      return {
        ordered: false,
        checked: (task[1] ?? "").toLowerCase() === "x",
        text: task[2] ?? ""
      };
    }
    return { ordered: false, text: raw };
  }

  const ordered = line.match(/^\s*\d+\.\s+(.*)$/);
  if (ordered) {
    return { ordered: true, text: ordered[1] ?? "" };
  }

  return null;
}

export function parseMarkdownBlocks(input: string): MarkdownBlock[] {
  const normalized = input.replace(/\r\n?/g, "\n");
  const lines = normalized.split("\n");
  const blocks: MarkdownBlock[] = [];
  let index = 0;

  while (index < lines.length) {
    const line = lines[index] ?? "";
    const trimmed = line.trim();

    if (trimmed.length === 0) {
      index += 1;
      continue;
    }

    // Fenced code block
    const fenceMatch = trimmed.match(/^```([\w.+-]*)\s*$/);
    if (fenceMatch) {
      const language = fenceMatch[1] ?? "";
      const codeLines: string[] = [];
      index += 1;
      while (index < lines.length && !(lines[index] ?? "").trim().startsWith("```")) {
        codeLines.push(lines[index] ?? "");
        index += 1;
      }
      if (index < lines.length) {
        index += 1;
      }
      blocks.push({ kind: "code", language, content: codeLines.join("\n") });
      continue;
    }

    // Heading
    const headingMatch = line.match(/^\s*(#{1,4})\s+(.*)$/);
    if (headingMatch) {
      const level = Math.min(4, Math.max(1, (headingMatch[1] ?? "#").length)) as 1 | 2 | 3 | 4;
      blocks.push({ kind: "heading", level, text: (headingMatch[2] ?? "").replace(/\s+#+\s*$/, "").trim() });
      index += 1;
      continue;
    }

    // Horizontal rule
    if (isHorizontalRule(line)) {
      blocks.push({ kind: "hr" });
      index += 1;
      continue;
    }

    // Table
    if (line.includes("|") && index + 1 < lines.length && isTableSeparator(lines[index + 1] ?? "")) {
      const headers = splitTableRow(line);
      const rows: string[][] = [];
      index += 2;
      while (index < lines.length) {
        const rowLine = lines[index] ?? "";
        if (rowLine.trim().length === 0 || !rowLine.includes("|")) {
          break;
        }
        rows.push(splitTableRow(rowLine));
        index += 1;
      }
      blocks.push({ kind: "table", headers, rows });
      continue;
    }

    // Blockquote
    if (/^\s*>/.test(line)) {
      const quoteLines: string[] = [];
      while (index < lines.length && /^\s*>/.test(lines[index] ?? "")) {
        quoteLines.push((lines[index] ?? "").replace(/^\s*>\s?/, ""));
        index += 1;
      }
      blocks.push({ kind: "blockquote", lines: quoteLines });
      continue;
    }

    // List
    const firstListItem = parseListItem(line);
    if (firstListItem) {
      const ordered = firstListItem.ordered;
      const items: Array<{ text: string; checked?: boolean }> = [{
        text: firstListItem.text,
        ...(firstListItem.checked !== undefined ? { checked: firstListItem.checked } : {})
      }];
      index += 1;
      while (index < lines.length) {
        const nextLine = lines[index] ?? "";
        if (nextLine.trim().length === 0) {
          break;
        }
        const parsed = parseListItem(nextLine);
        if (parsed && parsed.ordered === ordered) {
          items.push({
            text: parsed.text,
            ...(parsed.checked !== undefined ? { checked: parsed.checked } : {})
          });
          index += 1;
          continue;
        }
        if (/^\s{2,}/.test(nextLine) && items.length > 0) {
          const last = items[items.length - 1]!;
          last.text = `${last.text}\n${nextLine.trim()}`;
          index += 1;
          continue;
        }
        break;
      }
      blocks.push({ kind: "list", ordered, items });
      continue;
    }

    // Paragraph
    const paragraphLines: string[] = [line];
    index += 1;
    while (index < lines.length) {
      const nextLine = lines[index] ?? "";
      const nextTrimmed = nextLine.trim();
      if (nextTrimmed.length === 0
        || nextTrimmed.startsWith("```")
        || /^\s*#{1,4}\s+/.test(nextLine)
        || isHorizontalRule(nextLine)
        || /^\s*>/.test(nextLine)
        || parseListItem(nextLine) !== null
        || (nextLine.includes("|") && index + 1 < lines.length && isTableSeparator(lines[index + 1] ?? ""))) {
        break;
      }
      paragraphLines.push(nextLine);
      index += 1;
    }
    blocks.push({ kind: "paragraph", lines: paragraphLines });
  }

  return blocks;
}

function isSafeLinkUrl(url: string): boolean {
  try {
    const parsed = new URL(url);
    return parsed.protocol === "https:" || parsed.protocol === "http:" || parsed.protocol === "mailto:";
  } catch {
    return false;
  }
}

const inlinePattern = /(`[^`]+`|\*\*[^*\n]+?\*\*|__[^_\n]+?__|~~[^~\n]+?~~|\*[^*\n]+?\*|\[[^\]\n]+\]\([^)\s]+\))/g;

export function renderInlineMarkdown(text: string, keyPrefix: string): ReactNode[] {
  const nodes: ReactNode[] = [];
  let lastIndex = 0;
  let tokenIndex = 0;

  for (const match of text.matchAll(inlinePattern)) {
    const matchText = match[0];
    const start = match.index ?? 0;
    if (start > lastIndex) {
      nodes.push(text.slice(lastIndex, start));
    }

    const key = `${keyPrefix}-${tokenIndex++}`;
    if (matchText.startsWith("`") && matchText.endsWith("`")) {
      nodes.push(<code key={key}>{matchText.slice(1, -1)}</code>);
    } else if ((matchText.startsWith("**") && matchText.endsWith("**"))
      || (matchText.startsWith("__") && matchText.endsWith("__"))) {
      nodes.push(<strong key={key}>{renderInlineMarkdown(matchText.slice(2, -2), `${key}-b`)}</strong>);
    } else if (matchText.startsWith("~~") && matchText.endsWith("~~")) {
      nodes.push(<del key={key}>{renderInlineMarkdown(matchText.slice(2, -2), `${key}-d`)}</del>);
    } else if (matchText.startsWith("*") && matchText.endsWith("*")) {
      nodes.push(<em key={key}>{renderInlineMarkdown(matchText.slice(1, -1), `${key}-i`)}</em>);
    } else if (matchText.startsWith("[")) {
      const linkMatch = matchText.match(/^\[([^\]]+)\]\(([^)\s]+)\)$/);
      const label = linkMatch?.[1] ?? matchText;
      const href = linkMatch?.[2] ?? "";
      if (isSafeLinkUrl(href)) {
        nodes.push(
          <a key={key} href={href} target="_blank" rel="noreferrer noopener">
            {label}
          </a>
        );
      } else {
        nodes.push(label);
      }
    } else {
      nodes.push(matchText);
    }

    lastIndex = start + matchText.length;
  }

  if (lastIndex < text.length) {
    nodes.push(text.slice(lastIndex));
  }

  return nodes;
}

function renderLinesWithBreaks(lines: string[], keyPrefix: string): ReactNode {
  return lines.map((line, index) => (
    <Fragment key={`${keyPrefix}-l-${index}`}>
      {index > 0 ? <br /> : null}
      {renderInlineMarkdown(line, `${keyPrefix}-l-${index}`)}
    </Fragment>
  ));
}

export function MarkdownMessage({ content }: { content: string }) {
  const blocks = parseMarkdownBlocks(content);
  if (blocks.length === 0) {
    return <p>{content}</p>;
  }

  return (
    <div className="markdown-body">
      {blocks.map((block, index) => {
        const key = `md-${index}`;
        switch (block.kind) {
          case "heading": {
            const inner = renderInlineMarkdown(block.text, key);
            if (block.level === 1) {
              return <h3 className="md-h1" key={key}>{inner}</h3>;
            }
            if (block.level === 2) {
              return <h4 className="md-h2" key={key}>{inner}</h4>;
            }
            if (block.level === 3) {
              return <h5 className="md-h3" key={key}>{inner}</h5>;
            }
            return <h6 className="md-h4" key={key}>{inner}</h6>;
          }
          case "paragraph":
            return <p key={key}>{renderLinesWithBreaks(block.lines, key)}</p>;
          case "code":
            return (
              <pre className="md-code" key={key}>
                {block.language ? <span className="md-code-lang">{block.language}</span> : null}
                <code>{block.content}</code>
              </pre>
            );
          case "blockquote":
            return (
              <blockquote className="md-quote" key={key}>
                {renderLinesWithBreaks(block.lines, key)}
              </blockquote>
            );
          case "hr":
            return <hr className="md-hr" key={key} />;
          case "list": {
            const ListTag = block.ordered ? "ol" : "ul";
            return (
              <ListTag className={block.ordered ? "md-ol" : "md-ul"} key={key}>
                {block.items.map((item, itemIndex) => {
                  const itemLines = item.text.split("\n");
                  return (
                    <li key={`${key}-i-${itemIndex}`} className={item.checked !== undefined ? "md-task-item" : undefined}>
                      {item.checked !== undefined ? (
                        <span className={`md-checkbox ${item.checked ? "is-checked" : ""}`} aria-hidden="true">
                          {item.checked ? "✓" : ""}
                        </span>
                      ) : null}
                      <span>{renderLinesWithBreaks(itemLines, `${key}-i-${itemIndex}`)}</span>
                    </li>
                  );
                })}
              </ListTag>
            );
          }
          case "table":
            return (
              <div className="md-table-wrap" key={key}>
                <table className="md-table">
                  <thead>
                    <tr>
                      {block.headers.map((header, cellIndex) => (
                        <th key={`${key}-th-${cellIndex}`}>
                          {renderInlineMarkdown(header, `${key}-th-${cellIndex}`)}
                        </th>
                      ))}
                    </tr>
                  </thead>
                  <tbody>
                    {block.rows.map((row, rowIndex) => (
                      <tr key={`${key}-tr-${rowIndex}`}>
                        {block.headers.map((_, cellIndex) => (
                          <td key={`${key}-td-${rowIndex}-${cellIndex}`}>
                            {renderInlineMarkdown(row[cellIndex] ?? "", `${key}-td-${rowIndex}-${cellIndex}`)}
                          </td>
                        ))}
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            );
        }
      })}
    </div>
  );
}
