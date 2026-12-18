import Link from "next/link";
import { SEASON_ID, apiGet, type RankingPage } from "@/lib/api";
import { num, pct } from "@/lib/format";

const PAGE_SIZE = 50;

type Props = { searchParams: Promise<{ page?: string }> };

export default async function RankingPageView({ searchParams }: Props) {
  const { page } = await searchParams;
  const current = Math.max(1, Number(page) || 1);
  const data = await apiGet<RankingPage>(`/seasons/${SEASON_ID}/ranking?page=${current}&size=${PAGE_SIZE}`);
  const lastPage = Math.max(1, Math.ceil(data.totalCount / PAGE_SIZE));

  return (
    <>
      <h1>
        시즌 {SEASON_ID} 랭킹 <span className="muted">· {data.totalCount.toLocaleString()}명</span>
      </h1>

      <table>
        <thead>
          <tr>
            <th className="num">순위</th>
            <th>닉네임</th>
            <th className="num">포인트</th>
            <th className="num">경기</th>
            <th className="num">승률</th>
            <th className="num">KDA</th>
            <th className="num">헤드샷</th>
          </tr>
        </thead>
        <tbody>
          {data.items.map((r) => (
            <tr key={r.playerId}>
              <td className="num">{r.rankNo.toLocaleString()}</td>
              <td>
                <Link href={`/players/${r.playerId}`}>{r.nickname}</Link>
              </td>
              <td className="num">{r.rankPoint.toLocaleString()}</td>
              <td className="num">{r.matches.toLocaleString()}</td>
              <td className="num">{pct(r.winRate)}</td>
              <td className="num">{num(r.kda)}</td>
              <td className="num">{pct(r.headshotRate)}</td>
            </tr>
          ))}
        </tbody>
      </table>

      <div className="pager">
        {current > 1 ? <Link href={`/ranking?page=${current - 1}`}>← 이전</Link> : <span className="muted">← 이전</span>}
        <span className="muted">
          {current} / {lastPage}
        </span>
        {current < lastPage ? <Link href={`/ranking?page=${current + 1}`}>다음 →</Link> : <span className="muted">다음 →</span>}
      </div>
    </>
  );
}
