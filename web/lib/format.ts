export const pct = (v: number | null | undefined) => (v == null ? "-" : `${(v * 100).toFixed(1)}%`);

export const num = (v: number | null | undefined, digits = 2) => (v == null ? "-" : v.toFixed(digits));

export const date = (iso: string) =>
  new Intl.DateTimeFormat("ko-KR", { dateStyle: "short", timeStyle: "short", timeZone: "Asia/Seoul" }).format(new Date(iso));
