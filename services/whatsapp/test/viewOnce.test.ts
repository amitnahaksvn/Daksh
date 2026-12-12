import assert from "node:assert/strict";
import { describe, it } from "node:test";
import type { WAMessage } from "@whiskeysockets/baileys";
import { isViewOnceMessage } from "../src/messageContent.js";

const message = (messageValue?: WAMessage["message"], isViewOnce?: boolean): WAMessage =>
  ({ key: { remoteJid: "123@s.whatsapp.net", id: "m1", fromMe: false, ...(isViewOnce ? { isViewOnce: true } : {}) }, message: messageValue }) as WAMessage;

describe("isViewOnceMessage", () => {
  it("recognizes the unavailable-message marker used by linked devices", () => {
    assert.equal(isViewOnceMessage(message(undefined, true)), true);
  });

  it("recognizes every view-once wrapper version", () => {
    assert.equal(isViewOnceMessage(message({ viewOnceMessage: { message: { imageMessage: {} } } })), true);
    assert.equal(isViewOnceMessage(message({ viewOnceMessageV2: { message: { videoMessage: {} } } })), true);
    assert.equal(isViewOnceMessage(message({ viewOnceMessageV2Extension: { message: { audioMessage: {} } } })), true);
    assert.equal(isViewOnceMessage(message({ ephemeralMessage: { message: { viewOnceMessage: { message: { imageMessage: {} } } } } })), true);
  });

  it("recognizes a viewOnce flag on the underlying media", () => {
    assert.equal(isViewOnceMessage(message({ imageMessage: { viewOnce: true } })), true);
  });

  it("does not flag ordinary messages", () => {
    assert.equal(isViewOnceMessage(message({ conversation: "hello" })), false);
  });
});
