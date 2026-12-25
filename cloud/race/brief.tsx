import {
  useEffect,
  useRef,
  useState,
  memo,
  type RefObject,
  type ReactNode,
} from "react";
import { Bold, Italic, List, ListOrdered } from "lucide-react";
import {
  $getSelection,
  $isRangeSelection,
  $isElementNode,
  $isTextNode,
  $getRoot,
  createEditor,
  COMMAND_PRIORITY_HIGH,
  FORMAT_TEXT_COMMAND,
  type LexicalNode,
} from "lexical";
import {
  $convertFromMarkdownString,
  $convertToMarkdownString,
  BOLD_STAR,
  ITALIC_STAR,
  BOLD_ITALIC_STAR,
  UNORDERED_LIST,
  ORDERED_LIST,
} from "@lexical/markdown";
import { registerRichText } from "@lexical/rich-text";
import { registerHistory, createEmptyHistoryState } from "@lexical/history";
import {
  ListNode,
  ListItemNode,
  $isListNode,
  registerList,
  INSERT_ORDERED_LIST_COMMAND,
  INSERT_UNORDERED_LIST_COMMAND,
  REMOVE_LIST_COMMAND,
} from "@lexical/list";

const config = {
  nodes: [ListNode, ListItemNode],
  onError(error: Error) {
    throw error;
  },
};
const formats = [
  BOLD_ITALIC_STAR,
  BOLD_STAR,
  ITALIC_STAR,
  UNORDERED_LIST,
  ORDERED_LIST,
];

// Render only the supported formatting. All text stays in React text nodes.
function render(node: LexicalNode): ReactNode {
  const key = node.getKey();
  if ($isTextNode(node)) {
    const text = node.getTextContent();
    const content = node.hasFormat("bold") ? <strong>{text}</strong> : text;
    return node.hasFormat("italic") ? (
      <em key={key}>{content}</em>
    ) : (
      <span key={key}>{content}</span>
    );
  }
  if (!$isElementNode(node)) return <br key={key} />;
  const children = node.getChildren().map(render);
  if ($isListNode(node))
    return node.getListType() === "number" ? (
      <ol key={key} start={node.getStart()}>
        {children}
      </ol>
    ) : (
      <ul key={key}>{children}</ul>
    );
  if (node instanceof ListItemNode) return <li key={key}>{children}</li>;
  return <p key={key}>{children.length ? children : <br />}</p>;
}

export const Brief = memo(function Brief({ value }: { value: string }) {
  const parser = createEditor(config);
  let content: ReactNode;
  parser.update(
    () => {
      $convertFromMarkdownString(value, formats);
      content = $getRoot().getChildren().map(render);
    },
    { discrete: true },
  );
  return <div className="brief-text">{content}</div>;
});

export function BriefEditor({
  plans,
  focus,
}: {
  plans: RefObject<string>;
  focus: boolean;
}) {
  const box = useRef<HTMLDivElement>(null);
  const [editor] = useState(() => createEditor(config));
  const [active, setActive] = useState({
    bold: false,
    italic: false,
    list: "",
  });
  useEffect(() => {
    editor.setRootElement(box.current);
    const rich = registerRichText(editor);
    const list = registerList(editor);
    const history = registerHistory(editor, createEmptyHistoryState(), 300);
    // Ignore shortcuts for styles the Markdown field cannot represent.
    const restrict = editor.registerCommand(
      FORMAT_TEXT_COMMAND,
      (style) => style !== "bold" && style !== "italic",
      COMMAND_PRIORITY_HIGH,
    );
    editor.update(() => $convertFromMarkdownString(plans.current, formats), {
      discrete: true,
    });
    const listen = editor.registerUpdateListener(
      ({ editorState, dirtyElements }) =>
        editorState.read(() => {
          if (dirtyElements.size)
            plans.current = $getRoot().getTextContent().trim()
              ? $convertToMarkdownString(formats)
              : "";
          const selection = $getSelection();
          if (!$isRangeSelection(selection)) return;
          const parent = selection.anchor
            .getNode()
            .getParents()
            .find($isListNode);
          setActive({
            bold: selection.hasFormat("bold"),
            italic: selection.hasFormat("italic"),
            list: parent?.getListType() ?? "",
          });
        }),
    );
    if (focus) editor.focus();
    return () => {
      listen();
      restrict();
      history();
      list();
      rich();
      editor.setRootElement(null);
    };
  }, [editor, plans, focus]);
  const actions = [
    [
      "Bold",
      Bold,
      active.bold,
      () => editor.dispatchCommand(FORMAT_TEXT_COMMAND, "bold"),
    ],
    [
      "Italic",
      Italic,
      active.italic,
      () => editor.dispatchCommand(FORMAT_TEXT_COMMAND, "italic"),
    ],
    [
      "Bulleted list",
      List,
      active.list === "bullet",
      () =>
        editor.dispatchCommand(
          active.list === "bullet"
            ? REMOVE_LIST_COMMAND
            : INSERT_UNORDERED_LIST_COMMAND,
          undefined,
        ),
    ],
    [
      "Numbered list",
      ListOrdered,
      active.list === "number",
      () =>
        editor.dispatchCommand(
          active.list === "number"
            ? REMOVE_LIST_COMMAND
            : INSERT_ORDERED_LIST_COMMAND,
          undefined,
        ),
    ],
  ] as const;
  return (
    <>
      <div role="group" aria-label="Formatting">
        {actions.map(([name, Icon, pressed, run]) => (
          <button
            key={name}
            type="button"
            title={name}
            aria-label={name}
            aria-pressed={pressed}
            onMouseDown={(e) => e.preventDefault()}
            onClick={() => {
              editor.focus(run);
            }}
          >
            <Icon size={19} />
          </button>
        ))}
      </div>
      <div
        ref={box}
        role="textbox"
        aria-label="Plans and goals"
        aria-multiline="true"
        className="brief-text"
        contentEditable
        onPasteCapture={(e) => {
          e.preventDefault();
          e.stopPropagation();
          const text = e.clipboardData.getData("text/plain");
          if (text)
            editor.update(() => {
              const selection = $getSelection();
              if (!$isRangeSelection(selection)) return;
              const [first, ...rest] = text.split(/\r\n?|\n/);
              selection.insertText(first);
              for (const line of rest) {
                selection.insertParagraph();
                selection.insertText(line);
              }
            });
        }}
        onDropCapture={(e) => {
          e.preventDefault();
          e.stopPropagation();
        }}
      />
    </>
  );
}
