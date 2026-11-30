import { useEffect, useRef, useState, type KeyboardEvent } from "react";

function cancelConfirmation(token: string | null): void {
  if (token) void window.coach.cancelDelete(token).catch(() => {});
}

function shouldDismissWhenHidden(submitting: boolean): boolean {
  return document.hidden && !submitting;
}

function useDeleteConfirmation(close: () => void) {
  const dialog = useRef<HTMLDialogElement>(null);
  const cancel = useRef<HTMLButtonElement>(null);
  const token = useRef<string | null>(null);
  const submitting = useRef(false);
  const [ready, setReady] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState(false);
  const dismiss = () => {
    dialog.current?.close();
    close();
  };
  useEffect(() => {
    let active = true;
    dialog.current!.showModal();
    cancel.current!.focus();
    void window.coach.requestDelete().then(
      (value) => {
        if (active) {
          token.current = value;
          setReady(true);
        } else void window.coach.cancelDelete(value).catch(() => {});
      },
      () => {
        if (active) setError(true);
      },
    );
    const hide = () => {
      if (shouldDismissWhenHidden(submitting.current)) {
        dialog.current?.close();
        close();
      }
    };
    document.addEventListener("visibilitychange", hide);
    return () => {
      active = false;
      document.removeEventListener("visibilitychange", hide);
      cancelConfirmation(token.current);
      dialog.current?.close();
    };
  }, [close]);
  return {
    dialog,
    cancel,
    token,
    submitting,
    ready,
    busy,
    error,
    setBusy,
    dismiss,
  };
}

function trapTabFocus(event: KeyboardEvent<HTMLDialogElement>): void {
  if (event.key !== "Tab") return;
  event.preventDefault();
  const buttons = [
    ...event.currentTarget.querySelectorAll<HTMLButtonElement>(
      "button:not(:disabled)",
    ),
  ];
  const index = buttons.findIndex(
    (button) => button === document.activeElement,
  );
  (
    buttons[
      (index + (event.shiftKey ? buttons.length - 1 : 1)) % buttons.length
    ] ?? event.currentTarget
  ).focus();
}

export function DeleteDialog({
  close,
  confirm,
}: {
  close(): void;
  confirm(token: string): Promise<void>;
}) {
  const {
    dialog,
    cancel,
    token,
    submitting,
    ready,
    busy,
    error,
    setBusy,
    dismiss,
  } = useDeleteConfirmation(close);
  return (
    <dialog
      ref={dialog}
      className="delete-dialog"
      tabIndex={-1}
      aria-labelledby="delete-title"
      aria-describedby="delete-description"
      aria-busy={busy}
      onKeyDown={trapTabFocus}
      onCancel={(event) => {
        event.preventDefault();
        if (!submitting.current) dismiss();
      }}
    >
      <h2 id="delete-title">すべての記録を削除しますか？</h2>
      <p id="delete-description">削除した記録は元に戻せません。</p>
      {error && (
        <span className="delete-error" role="alert">
          確認を取得できません。閉じて再試行してください。
        </span>
      )}
      <footer>
        <button
          ref={cancel}
          className="delete-cancel"
          disabled={busy}
          onClick={dismiss}
        >
          キャンセル
        </button>
        <button
          className="delete-confirm"
          disabled={busy || !ready}
          onClick={async () => {
            if (submitting.current || !token.current) return;
            submitting.current = true;
            setBusy(true);
            const value = token.current;
            token.current = null;
            await confirm(value);
            dismiss();
          }}
        >
          記録を削除
        </button>
      </footer>
    </dialog>
  );
}
