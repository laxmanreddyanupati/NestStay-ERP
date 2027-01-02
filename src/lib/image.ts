// Shrinks a photo in the browser until it fits the server's limit. Redrawing also removes location data.
export async function optimize(file: File, limit = 512 * 1024) {
  if (!["image/jpeg", "image/png", "image/webp"].includes(file.type) || file.size > 12 * 1024 * 1024) throw new Error("Choose a JPG, PNG or WebP image up to 12 MB.");
  const bitmap = await createImageBitmap(file);
  try {
    const scale = Math.min(1, 1600 / Math.max(bitmap.width, bitmap.height)), canvas = document.createElement("canvas");
    [canvas.width, canvas.height] = [Math.max(1, Math.round(bitmap.width * scale)), Math.max(1, Math.round(bitmap.height * scale))];
    const context = canvas.getContext("2d")!;
    context.fillStyle = "#fff";
    context.fillRect(0, 0, canvas.width, canvas.height);
    context.drawImage(bitmap, 0, 0, canvas.width, canvas.height);
    for (const quality of [0.83, 0.68, 0.5, 0.35]) {
      const blob = await new Promise<Blob | null>((done) => canvas.toBlob(done, "image/jpeg", quality));
      if (blob && blob.size <= limit) return new File([blob], file.name.replace(/\.\w+$/, "") + ".jpg", { type: "image/jpeg" });
    }
    throw new Error("Crop this image and try again.");
  } finally { bitmap.close(); }
}

// For a photo taken on a phone: reduced when the browser can do it, sent as it is when it cannot.
export async function reducePhoto(form: FormData, field = "file") {
  const file = form.get(field);
  if (!(file instanceof File) || !file.size || !file.type.startsWith("image/")) return;
  const smaller = await optimize(file, 1024 * 1024).catch(() => undefined);
  if (smaller) form.set(field, smaller, smaller.name);
}
