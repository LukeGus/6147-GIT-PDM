import { ApiError, signInUrl } from "./client";

// Sends files as a form with upload progress (fetch has no upload progress yet).
export function uploadFiles<T>(path: string, files: File[], onProgress: (fraction: number) => void): Promise<T> {
  return new Promise((resolve, reject) => {
    const form = new FormData();
    for (const f of files) form.append("files", f, f.name);
    const xhr = new XMLHttpRequest();
    xhr.open("POST", "/api" + path);
    xhr.setRequestHeader("X-Pdm-Csrf", "1");
    xhr.setRequestHeader("Accept", "application/json");
    xhr.upload.onprogress = (e) => e.lengthComputable && onProgress(e.loaded / e.total);
    xhr.onerror = () => reject(new ApiError(0, "Could not reach the server. Check your connection, then try again."));
    xhr.onload = () => {
      if (xhr.status === 401) {
        location.assign(signInUrl());
        reject(new ApiError(401, "Signing you in again."));
        return;
      }
      let body: unknown = null;
      try {
        body = JSON.parse(xhr.responseText);
      } catch {
        body = null;
      }
      if (xhr.status >= 200 && xhr.status < 300) resolve(body as T);
      else {
        const detail = (body as { detail?: string } | null)?.detail;
        reject(new ApiError(xhr.status, detail || (xhr.status === 413 ? "That is too much at once. Send fewer files." : `The server said ${xhr.status}. Try again.`)));
      }
    };
    xhr.send(form);
  });
}
