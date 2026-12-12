import { normalizeMessageContent, type WAMessage } from "@whiskeysockets/baileys";

/** WhatsApp can expose a view-once message as a key marker, a wrapper, or a flag on the media payload. */
export function isViewOnceMessage(message: WAMessage): boolean {
  if ((message.key as { isViewOnce?: boolean }).isViewOnce) return true;

  const content = message.message;
  if (!content) return false;
  if (hasViewOnceWrapper(content)) return true;

  const normalized = normalizeMessageContent(content);
  return Boolean(
    normalized?.imageMessage?.viewOnce ||
    normalized?.videoMessage?.viewOnce ||
    normalized?.audioMessage?.viewOnce,
  );
}

function hasViewOnceWrapper(content: WAMessage["message"], depth = 0): boolean {
  if (!content || depth > 5) return false;
  if (content.viewOnceMessage || content.viewOnceMessageV2 || content.viewOnceMessageV2Extension) return true;
  return hasViewOnceWrapper(content.ephemeralMessage?.message, depth + 1);
}
