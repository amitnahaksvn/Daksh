# Telegram integration — media storage

The Telegram bridge downloads eligible attachments immediately when a message arrives and stores the
complete bytes in MongoDB's `telegramMedia` collection. It also checks older messages when the chat history
is loaded, so media is not skipped after an arbitrary download budget.

This covers normal photos, videos, audio, voice messages, documents and stickers exposed by GramJS,
including one-time/self-destructing media that remains downloadable when the event arrives. Capture is
best-effort: Telegram can remove self-destructing media before the bridge downloads it, and files larger
than 14 MB cannot be stored in one MongoDB document. Secret-chat media is not supported by this bridge's
current GramJS session model.
