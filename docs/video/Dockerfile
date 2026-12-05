# Tools for making the video guide: Node, Playwright (records the app) and Remotion (builds the video).
# Nothing needs to be installed on your computer except Docker. See README.md in this folder.
FROM node:22-bookworm

RUN apt-get update \
 && apt-get install -y --no-install-recommends fonts-noto-core fonts-noto-color-emoji \
 && rm -rf /var/lib/apt/lists/*

# Packages live in /video/node_modules; the project folder is mounted at /video/app,
# and Node finds the packages one folder up.
WORKDIR /video
COPY package.json ./
RUN npm install --no-audit --no-fund
RUN npx playwright install --with-deps chromium

WORKDIR /video/app
