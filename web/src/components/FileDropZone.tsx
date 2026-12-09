import { useId, useRef, useState } from "react";

import type { DraftFile } from "../lib/api";

function formatSize(bytes: number): string {
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${Math.round(bytes / 1024)} KB`;
  return `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
}

/**
 * Attaching files: drag and drop, or the operating system's own picker.
 *
 * The screen this replaces asked the lawyer to type a full path by hand. Beyond being
 * unpleasant, it meant the draft referenced a file rather than holding it, so moving or
 * renaming the original silently broke a filing that still looked complete. Both a picker
 * and a drop hand over bytes rather than a path, and the bytes are what gets stored.
 *
 * Drag and drop is never the only way in. It cannot be done from a keyboard at all, so the
 * zone is also a real button that opens the native picker — SC 2.1.3 allows no exceptions,
 * and SC 2.5.7 asks that anything draggable have a single-pointer alternative.
 */
export function FileDropZone({
  files,
  busy,
  onAdd,
  onRemove,
}: {
  files: DraftFile[];
  busy: boolean;
  onAdd: (files: FileList) => void;
  onRemove: (fileId: string) => void;
}) {
  const inputId = useId();
  const helpId = useId();
  const input = useRef<HTMLInputElement>(null);
  const [dragging, setDragging] = useState(false);

  function handleDrop(event: React.DragEvent) {
    event.preventDefault();
    setDragging(false);
    if (event.dataTransfer.files.length > 0) onAdd(event.dataTransfer.files);
  }

  return (
    <div className="field">
      <span className="field-label" id={`${inputId}-label`}>
        קבצים להגשה
      </span>

      {/* A button, not a div with a click handler: it has to be reachable and operable
          from the keyboard, and announce itself as something that can be activated. */}
      <button
        type="button"
        className={dragging ? "dropzone is-dragging" : "dropzone"}
        aria-describedby={helpId}
        disabled={busy}
        onClick={() => input.current?.click()}
        onDragOver={(e) => {
          e.preventDefault();
          setDragging(true);
        }}
        onDragLeave={() => setDragging(false)}
        onDrop={handleDrop}
      >
        <span className="dropzone-icon" aria-hidden="true">
          ⬆
        </span>
        <span className="dropzone-title">
          {busy ? "מעתיק קבצים…" : "גררו קבצים לכאן, או לחצו לבחירה מהמחשב"}
        </span>
        <span className="dropzone-hint">לחיצה תפתח את חלון בחירת הקבצים של ווינדוס</span>
      </button>

      <p id={helpId} className="field-help">
        אפשר לצרף כמה קבצים. עותק של כל קובץ נשמר בטיוטה מיד, כך ששינוי או מחיקה של המקור
        במחשב לא ישפיעו על ההגשה.
      </p>

      <input
        ref={input}
        id={inputId}
        type="file"
        multiple
        className="sr-only"
        onChange={(e) => {
          if (e.target.files?.length) onAdd(e.target.files);
          // Cleared so choosing the same file twice in a row still fires a change.
          e.target.value = "";
        }}
      />

      {files.length > 0 && (
        <ul className="file-list">
          {files.map((file) => (
            <li key={file.id} className="file-item">
              <span className="file-name">
                <bdi>{file.originalName}</bdi>
              </span>
              <span className="text-muted">
                <bdi className="num">{formatSize(file.sizeBytes)}</bdi>
              </span>
              <button
                type="button"
                className="btn-secondary btn-small"
                onClick={() => onRemove(file.id)}
              >
                {/* SC 2.4.9: the name has to identify which file, not just "הסר". */}
                הסר את <bdi>{file.originalName}</bdi>
              </button>
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}
