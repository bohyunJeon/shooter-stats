"use client";

export default function ErrorView({ reset }: { error: Error; reset: () => void }) {
  return (
    <div className="error">
      <p>데이터를 불러오지 못했습니다. API 서버(http://localhost:5080)가 실행 중인지 확인하세요.</p>
      <button onClick={() => reset()}>다시 시도</button>
    </div>
  );
}
