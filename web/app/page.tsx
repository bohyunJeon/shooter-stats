import Link from "next/link";
import { apiGet, type PlayerItem } from "@/lib/api";

type Props = { searchParams: Promise<{ q?: string }> };

export default async function SearchPage({ searchParams }: Props) {
  const { q } = await searchParams;
  const query = q?.trim() ?? "";
  const players = query.length >= 2 ? await apiGet<PlayerItem[]>(`/players?nickname=${encodeURIComponent(query)}`) : null;

  return (
    <>
      <h1>전적 검색</h1>
      <form className="search" action="/" method="get">
        <input name="q" defaultValue={query} placeholder="닉네임을 입력하세요 (2자 이상, 예: player_00)" autoFocus />
        <button type="submit">검색</button>
      </form>

      {query.length === 1 && <p className="muted">닉네임은 2자 이상 입력하세요.</p>}

      {players && players.length === 0 && <p className="muted">“{query}”로 시작하는 플레이어가 없습니다.</p>}

      {players && players.length > 0 && (
        <table>
          <thead>
            <tr>
              <th>닉네임</th>
              <th>지역</th>
            </tr>
          </thead>
          <tbody>
            {players.map((p) => (
              <tr key={p.playerId}>
                <td>
                  <Link href={`/players/${p.playerId}`}>{p.nickname}</Link>
                </td>
                <td>{p.region}</td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </>
  );
}
