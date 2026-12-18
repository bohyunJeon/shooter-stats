// 서버 컴포넌트에서만 쓰는 API 클라이언트. 전적·랭킹은 SSR로 매 요청 최신 값을 렌더링한다.
import "server-only";

const BASE_URL = process.env.API_BASE_URL ?? "http://localhost:5080/api/v1";

export const SEASON_ID = Number(process.env.DEFAULT_SEASON_ID ?? "1");

export class ApiError extends Error {
  constructor(
    public readonly status: number,
    message: string,
  ) {
    super(message);
  }
}

export async function apiGet<T>(path: string): Promise<T> {
  const res = await fetch(`${BASE_URL}${path}`, { cache: "no-store" });
  if (!res.ok) {
    throw new ApiError(res.status, `API ${res.status}: ${path}`);
  }
  return (await res.json()) as T;
}

// ---- 응답 타입 (API의 DTO와 맞춘다) ----

export type PlayerItem = { playerId: number; nickname: string; region: string };

export type PlayerSummary = {
  playerId: number;
  nickname: string;
  region: string;
  matches: number;
  wins: number;
  kills: number;
  deaths: number;
  assists: number;
  headshots: number;
  rankPoint: number;
  rankNo: number | null;
  winRate: number | null;
  kda: number | null;
  headshotRate: number | null;
  accuracy: number | null;
};

export type RecentMatch = {
  matchId: number;
  startedAt: string;
  mapName: string;
  mode: string;
  team: number;
  kills: number;
  deaths: number;
  assists: number;
  headshots: number;
  damageDealt: number;
  isWin: boolean;
};

export type PlayerSummaryResponse = { summary: PlayerSummary; recentMatches: RecentMatch[] };

export type WeaponStat = {
  weapon: string;
  kills: number;
  headshots: number;
  headshotRate: number | null;
  avgDistanceM: number | null;
};

export type RankingRow = {
  rankNo: number;
  playerId: number;
  nickname: string;
  rankPoint: number;
  matches: number;
  wins: number;
  kills: number;
  deaths: number;
  assists: number;
  winRate: number | null;
  kda: number | null;
  headshotRate: number | null;
};

export type RankingPage = { page: number; size: number; totalCount: number; items: RankingRow[] };
