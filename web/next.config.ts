import type { NextConfig } from "next";

const nextConfig: NextConfig = {
  reactStrictMode: true,
  // Docker 이미지용: node_modules 없이 실행되는 최소 서버(.next/standalone)를 만든다
  output: "standalone",
};

export default nextConfig;
