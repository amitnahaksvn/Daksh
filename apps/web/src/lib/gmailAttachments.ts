export type Attached = { fileName: string; mimeType: string; data: string; size: number };

export const MAX_ATTACHMENT_BYTES = 14 * 1024 * 1024;

/** Reads a chosen file as base64 for the send endpoint. */
export function readAttachment(file: File): Promise<Attached> {
  return new Promise((resolve, reject) => {
    const reader = new FileReader();
    reader.onerror = () => reject(new Error(`Could not read ${file.name}.`));
    reader.onload = () => resolve({ fileName: file.name, mimeType: file.type || "application/octet-stream", data: String(reader.result).split(",")[1] ?? "", size: file.size });
    reader.readAsDataURL(file);
  });
}
