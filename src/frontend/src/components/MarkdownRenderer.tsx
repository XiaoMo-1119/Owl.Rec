import type { ReactNode } from 'react';

function renderInline(text: string): ReactNode[] {
  const nodes: ReactNode[] = [];
  const regex = /(\*\*[^*]+\*\*|`[^`]+`)/g;
  let lastIndex = 0;
  let match: RegExpExecArray | null;
  let idx = 0;

  while ((match = regex.exec(text)) !== null) {
    if (match.index > lastIndex) {
      nodes.push(text.slice(lastIndex, match.index));
    }

    const token = match[0];
    if (token.startsWith('**') && token.endsWith('**')) {
      nodes.push(
        <strong key={idx++} className="font-bold text-white">
          {token.slice(2, -2)}
        </strong>
      );
    } else if (token.startsWith('`') && token.endsWith('`')) {
      nodes.push(
        <code
          key={idx++}
          className="px-1.5 py-0.5 mx-0.5 rounded bg-white/[0.08] border border-white/[0.1] font-mono-stats text-[10.5px] text-[#82DBF7]"
        >
          {token.slice(1, -1)}
        </code>
      );
    }

    lastIndex = match.index + token.length;
  }

  if (lastIndex < text.length) {
    nodes.push(text.slice(lastIndex));
  }

  return nodes;
}

export function MarkdownRenderer({ content }: { content: string }) {
  const lines = content.replace(/\r\n/g, '\n').split('\n');

  return (
    <div className="space-y-1.5 text-[11.5px] text-[#CDCECF] leading-relaxed">
      {lines.map((rawLine, idx) => {
        const line = rawLine.trim();
        if (!line) return <div key={idx} className="h-1" />;

        if (line === '---' || line === '***') {
          return <hr key={idx} className="border-white/[0.1] my-2" />;
        }

        if (line.startsWith('### ')) {
          return (
            <h4 key={idx} className="text-xs font-bold text-[#A6B0F2] pt-1.5 pb-0.5 tracking-wide">
              {renderInline(line.slice(4))}
            </h4>
          );
        }

        if (line.startsWith('## ')) {
          return (
            <h3 key={idx} className="text-[13px] font-extrabold text-white pt-1 pb-0.5">
              {renderInline(line.slice(3))}
            </h3>
          );
        }

        if (line.startsWith('# ')) {
          return (
            <h3 key={idx} className="text-[13px] font-extrabold text-white pt-1 pb-0.5">
              {renderInline(line.slice(2))}
            </h3>
          );
        }

        if (line.startsWith('- ') || line.startsWith('* ')) {
          return (
            <div key={idx} className="flex items-start gap-2 pl-1">
              <span className="w-1.5 h-1.5 rounded-full bg-[#82DBF7] mt-1.5 shrink-0" />
              <div className="min-w-0 flex-1">{renderInline(line.slice(2))}</div>
            </div>
          );
        }

        return <p key={idx}>{renderInline(line)}</p>;
      })}
    </div>
  );
}
