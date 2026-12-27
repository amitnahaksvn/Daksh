import { cleanup, render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { api } from "@/lib/api";
import { GmailMailbox } from "./GmailMailbox";

const item = { id: "demo", threadId: "thread", subject: "Sample email", from: "sender@example.test", snippet: "Hello", date: "2025-12-12", isUnread: true };
const button = (name: string | RegExp) => screen.findByRole("button", { name });

beforeEach(() => {
  vi.spyOn(api, "gmailMessages").mockResolvedValue({ messages: [item], nextPageToken: null });
  vi.spyOn(api, "gmailMessage").mockResolvedValue({ ...item, replyTo: "reply@example.test", body: "Hello", to: "owner@example.test", html: null });
});
afterEach(() => { cleanup(); vi.restoreAllMocks(); });

it("saves a draft separately from sending", async () => {
  const save = vi.spyOn(api, "saveGmailDraft").mockResolvedValue({ draftId: "draft" });
  const send = vi.spyOn(api, "sendGmailMessage").mockResolvedValue({ messageId: "sent" });
  render(<GmailMailbox showImages={false} initial={{ compose: true }} />);
  await userEvent.type(screen.getByLabelText("To"), "recipient@example.test");
  await userEvent.type(screen.getByLabelText("Subject"), "Draft");
  await userEvent.click(await button("Save draft"));
  expect(save).toHaveBeenCalledOnce();
  expect(send).not.toHaveBeenCalled();
  expect(await screen.findByText("Draft saved in Gmail.")).toBeInTheDocument();
});

it("replies in the original thread with the server's reply address visible", async () => {
  const reply = vi.spyOn(api, "replyGmail").mockResolvedValue({ messageId: "sent" });
  render(<GmailMailbox showImages={false} />);
  await userEvent.click(await button(/Sample email/));
  await userEvent.click(await button("Reply"));
  expect(screen.getByLabelText("To")).toHaveValue("reply@example.test");
  await userEvent.type(screen.getByLabelText("Message"), "Replying");
  await userEvent.click(await button("Send"));
  expect(reply).toHaveBeenCalledWith("demo", expect.objectContaining({ body: expect.stringContaining("Replying") }));
});

it("forwards only on send and leaves original attachments out by default", async () => {
  const forward = vi.spyOn(api, "forwardGmail").mockResolvedValue({ skipped: [] });
  render(<GmailMailbox showImages={false} />);
  await userEvent.click(await button(/Sample email/));
  await userEvent.click(await button("Forward"));
  expect(forward).not.toHaveBeenCalled();
  await userEvent.type(screen.getByLabelText("To"), "recipient@example.test");
  await userEvent.click(await button("Send"));
  expect(forward).toHaveBeenCalledWith("demo", expect.objectContaining({ to: "recipient@example.test" }), false);
});

it("keeps a message in Trash when permanent deletion is cancelled", async () => {
  const remove = vi.spyOn(api, "permanentlyDeleteGmail").mockResolvedValue({ id: "demo" });
  const confirm = vi.spyOn(window, "confirm").mockReturnValue(false);
  render(<GmailMailbox showImages={false} initial={{ query: "in:trash" }} />);
  await userEvent.click(await button(/Sample email/));
  await userEvent.click(await button("Delete forever"));
  expect(confirm).toHaveBeenCalledOnce();
  expect(remove).not.toHaveBeenCalled();
  expect(await button("Restore")).toBeInTheDocument();
});
