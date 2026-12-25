// A stand-in for the elements the shared identity check (signin_web/common.js) makes, over a
// page's own fake document. Its buttons answer only where style.css shows them.
const shownIn = { "Try again": ["failed"], "Use another device": ["failed"], Cancel: ["waiting", "failed"] };

export function identityPopup(document) {
  const make = document.createElement;
  const listen = document.addEventListener;
  const keys = [];
  let dialog = null;
  document.createElement = (tag) => {
    const made = make?.(tag) ?? {};
    const listeners = {};
    const attributes = {};
    made.children ??= [];
    made.append ??= (...added) => made.children.push(...added);
    made.addEventListener ??= (type, listener) => (listeners[type] ??= []).push(listener);
    made.fire ??= (type) => listeners[type]?.forEach((listener) => listener({}));
    const focus = made.focus;
    made.focus = () => {
      document.activeElement = made;
      focus?.call(made);
    };
    made.setAttribute ??= (name, value) => (attributes[name] = value);
    made.getAttribute ??= (name) => attributes[name] ?? null;
    if (tag === "dialog") {
      Object.assign(made, {
        open: false, show() { this.open = true; }, close() { this.open = false; },
        contains: (element) => element === made || within(made).includes(element),
      });
    }
    return made;
  };
  document.addEventListener = (type, listener) => {
    if (type === "keydown") {
      keys.push(listener);
    }
    listen?.(type, listener);
  };
  document.body = { append: (made) => (dialog = made) };
  const within = (element) => element.children.flatMap((each) => [each, ...within(each)]);
  const text = (id) => within(dialog).find((each) => each.id === id).textContent;
  return {
    get open() { return dialog?.open ?? false; },
    get state() { return dialog?.open ? dialog.className.split(" ")[1] : null; },
    get title() { return text("checking-title"); },
    get line() { return text("checking-line"); },
    get announced() { return within(dialog).find((each) => each.className === "says").getAttribute("aria-live") === "polite"; },
    press(label) {
      const button = within(dialog).find((each) => each.textContent === label);
      if (!dialog.open || button.disabled || !shownIn[label].includes(dialog.className.split(" ")[1])) {
        throw new Error(`the popup offers no ${label}`);
      }
      button.fire("click");
    },
    escape: () => keys.forEach((listener) => listener({ key: "Escape", preventDefault() {} })),
  };
}
