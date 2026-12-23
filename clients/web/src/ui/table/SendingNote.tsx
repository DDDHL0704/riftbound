import { useEffect, useState } from "react";

/** A command that has waited a second for the server's answer says so; a quicker one never does. */
export function SendingNote({ waiting }: { waiting: boolean }) {
  const [late, setLate] = useState(false);
  useEffect(() => {
    if (!waiting) return;
    const t = setTimeout(() => setLate(true), 1000);
    return () => {
      clearTimeout(t);
      setLate(false);
    };
  }, [waiting]);
  if (!waiting || !late) return null;
  return (
    <div className="conn conn--sending" role="status">
      正在提交…
    </div>
  );
}
