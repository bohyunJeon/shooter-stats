import { notFound } from "next/navigation";
import { ApiError, SEASON_ID, apiGet, type PlayerSummaryResponse, type WeaponStat } from "@/lib/api";
import { date, num, pct } from "@/lib/format";

type Props = { params: Promise<{ id: string }> };

export default async function PlayerPage({ params }: Props) {
  const { id } = await params;
  const playerId = Number(id);
  if (!Number.isInteger(playerId) || playerId <= 0) notFound();

  let data: PlayerSummaryResponse;
  let weapons: WeaponStat[];
  try {
    [data, weapons] = await Promise.all([
      apiGet<PlayerSummaryResponse>(`/players/${playerId}/summary?season=${SEASON_ID}&recent=20`),
      apiGet<WeaponStat[]>(`/players/${playerId}/weapons?season=${SEASON_ID}`),
    ]);
  } catch (e) {
    if (e instanceof ApiError && e.status === 404) notFound();
    throw e;
  }

  const s = data.summary;
  const stats: [string, string][] = [
    ["시즌 순위", s.rankNo ? `${s.rankNo.toLocaleString()}위` : "-"],
    ["랭크 포인트", s.rankPoint.toLocaleString()],
    ["경기", s.matches.toLocaleString()],
    ["승률", pct(s.winRate)],
    ["KDA", num(s.kda)],
    ["헤드샷", pct(s.headshotRate)],
    ["명중률", pct(s.accuracy)],
  ];

  return (
    <>
      <h1>
        {s.nickname} <span className="muted">· {s.region} · 시즌 {SEASON_ID}</span>
      </h1>

      <div className="card stats">
        {stats.map(([label, value]) => (
          <div className="stat" key={label}>
            <div className="label">{label}</div>
            <div className="value">{value}</div>
          </div>
        ))}
      </div>

      <h2>무기별 기록</h2>
      {weapons.length === 0 ? (
        <p className="muted">이번 시즌 킬 기록이 없습니다.</p>
      ) : (
        <table>
          <thead>
            <tr>
              <th>무기</th>
              <th className="num">킬</th>
              <th className="num">헤드샷</th>
              <th className="num">헤드샷 비율</th>
              <th className="num">평균 거리</th>
            </tr>
          </thead>
          <tbody>
            {weapons.map((w) => (
              <tr key={w.weapon}>
                <td>{w.weapon}</td>
                <td className="num">{w.kills.toLocaleString()}</td>
                <td className="num">{w.headshots.toLocaleString()}</td>
                <td className="num">{pct(w.headshotRate)}</td>
                <td className="num">{w.avgDistanceM == null ? "-" : `${num(w.avgDistanceM, 1)}m`}</td>
              </tr>
            ))}
          </tbody>
        </table>
      )}

      <h2>최근 매치</h2>
      {data.recentMatches.length === 0 ? (
        <p className="muted">이번 시즌 매치 기록이 없습니다.</p>
      ) : (
        <table>
          <thead>
            <tr>
              <th>결과</th>
              <th>시작</th>
              <th>맵</th>
              <th className="num">K / D / A</th>
              <th className="num">헤드샷</th>
              <th className="num">피해량</th>
            </tr>
          </thead>
          <tbody>
            {data.recentMatches.map((m) => (
              <tr key={m.matchId}>
                <td className={m.isWin ? "win" : "lose"}>{m.isWin ? "승리" : "패배"}</td>
                <td>{date(m.startedAt)}</td>
                <td>
                  {m.mapName} <span className="muted">{m.mode}</span>
                </td>
                <td className="num">
                  {m.kills} / {m.deaths} / {m.assists}
                </td>
                <td className="num">{m.headshots}</td>
                <td className="num">{m.damageDealt.toLocaleString()}</td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </>
  );
}
