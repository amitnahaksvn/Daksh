import { cleanup, render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { AssistantChat } from "./AssistantChat";
import { api, type GmailReview } from "@/lib/api";
import { gmailControl, type GmailAccount } from "@/lib/gmailControl";

const preview: GmailReview = {
  id: "p1", action: "send", label: "Send email", account: "one@example.test", target: "",
  to: "shop@example.test", subject: "Order", body: "Hello", editTo: true, editSubject: true, editBody: true,
  expiresAtUtc: "2030-05-04T00:00:00Z",
};
const account = (id: string) => ({ id, email: id + "@example.test", enabled: true } as GmailAccount);

describe("Gmail actions in chat", () => {
  beforeEach(() => {
    vi.spyOn(gmailControl, "accounts").mockResolvedValue([account("one"), account("two")]);
    vi.spyOn(api, "sendMessage").mockResolvedValue({ conversationId: "c1", messageId: "p1", reply: "Review.", provider: "test", isSimulated: false, gmailReview: preview });
    vi.spyOn(api, "decideGmail").mockResolvedValue({ reply: "Completed." });
  });
  afterEach(() => { cleanup(); vi.restoreAllMocks(); });
  async function ask() {
    render(<AssistantChat />);
    await userEvent.selectOptions(await screen.findByRole("combobox", { name: /Gmail/ }), "one");
    await userEvent.type(screen.getByLabelText("Message"), "Send an email");
    await userEvent.click(screen.getByRole("button", { name: "Send" }));
    expect(await screen.findByRole("region", { name: "Review Gmail action" })).toBeVisible();
    expect(api.sendMessage).toHaveBeenCalledWith("Send an email", undefined, "one");
    expect(api.decideGmail).not.toHaveBeenCalled();
  }

  it("submits the edited fields once, then replaces the card with the receipt", async () => {
    await ask();
    await userEvent.clear(screen.getByLabelText("To"));
    expect(screen.getByRole("button", { name: "Send email" })).toBeDisabled();
    await userEvent.type(screen.getByLabelText("To"), "help@example.test");
    await userEvent.type(screen.getByLabelText("Email text"), " there");
    await userEvent.click(screen.getByRole("button", { name: "Send email" }));
    expect(api.decideGmail).toHaveBeenCalledWith("p1", { confirm: true, to: "help@example.test", subject: "Order", body: "Hello there" });
    expect(await screen.findByText("Completed.")).toBeVisible();
    expect(screen.queryByLabelText("Email text")).toBeNull();
  });

  it("cancels without submitting the draft", async () => {
    await ask();
    await userEvent.click(screen.getByRole("button", { name: "Cancel" }));
    await waitFor(() => expect(api.decideGmail).toHaveBeenCalledWith("p1", { confirm: false }));
  });

  it("shows a permission change and never retries the write", async () => {
    await ask();
    vi.mocked(api.decideGmail).mockRejectedValueOnce(new Error("Sending is disabled."));
    await userEvent.click(screen.getByRole("button", { name: "Send email" }));
    expect(await screen.findByRole("alert")).toHaveTextContent("Sending is disabled.");
    expect(screen.queryByRole("button", { name: "Send email" })).toBeNull();
    expect(api.decideGmail).toHaveBeenCalledTimes(1);
  });
});
