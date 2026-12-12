import { act, cleanup, render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, describe, expect, it, vi } from "vitest";
import { ChatPhoto, JumpToLatest, useChatScroll } from "./ChatParts";

afterEach(cleanup);

describe("chat photo", () => {
  it("opens over the chat, not in another tab, and closes with Escape", async () => {
    const { container } = render(<ChatPhoto src="blob:x" alt="WhatsApp photo" />);
    expect(container.querySelector("a")).toBeNull();
    await userEvent.click(screen.getByRole("button", { name: "View WhatsApp photo" }));
    expect(screen.getByRole("dialog", { name: "WhatsApp photo" })).toBeTruthy();
    await userEvent.keyboard("{Escape}");
    expect(screen.queryByRole("dialog")).toBeNull();
  });
});

describe("thread scrolling", () => {
  function Thread({ messages }: { messages: { messageId: string; fromMe: boolean }[] }) {
    const s = useChatScroll(messages);
    return (<><div data-testid="box" ref={s.scrollRef} onScroll={s.onScroll} />{s.away && <JumpToLatest unseen={s.unseen} onClick={s.toBottom} />}</>);
  }
  const m = (messageId: string, fromMe = false) => ({ messageId, fromMe });

  it("follows new messages at the bottom, stays put when reading above, and jumps for your own", () => {
    const view = render(<Thread messages={[m("1")]} />);
    const box = screen.getByTestId("box");
    Object.defineProperties(box, { scrollHeight: { value: 1000, configurable: true }, clientHeight: { value: 200 } });
    const scrollTo = (top: number) => act(() => { box.scrollTop = top; box.dispatchEvent(new Event("scroll", { bubbles: true })); });

    view.rerender(<Thread messages={[m("1"), m("2")]} />);
    expect(box.scrollTop).toBe(1000);

    scrollTo(100);
    view.rerender(<Thread messages={[m("1"), m("2"), m("3"), m("4")]} />);
    expect(box.scrollTop).toBe(100);
    expect(screen.getByRole("button", { name: "2 new, jump to latest" })).toBeTruthy();

    view.rerender(<Thread messages={[m("1"), m("2"), m("3"), m("4"), m("5", true)]} />);
    expect(box.scrollTop).toBe(1000);
    expect(screen.queryByRole("button")).toBeNull();
    vi.restoreAllMocks();
  });
});
