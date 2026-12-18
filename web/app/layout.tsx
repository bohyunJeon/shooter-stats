import type { Metadata } from "next";
import Link from "next/link";
import "./globals.css";

export const metadata: Metadata = {
  title: "Shooter Stats",
  description: "가상 슈팅 게임 전적·랭킹 조회",
};

export default function RootLayout({ children }: { children: React.ReactNode }) {
  return (
    <html lang="ko">
      <body>
        <header className="top">
          <Link href="/" className="brand">
            Shooter Stats
          </Link>
          <nav>
            <Link href="/">전적 검색</Link>
            <Link href="/ranking">시즌 랭킹</Link>
          </nav>
        </header>
        <main className="page">{children}</main>
      </body>
    </html>
  );
}
