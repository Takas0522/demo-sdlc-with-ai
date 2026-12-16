FROM mcr.microsoft.com/devcontainers/javascript-node:24-bookworm

ARG PLAYWRIGHT_VERSION=1.65.2
ARG COPILOT_VERSION=1.0.126

ENV PLAYWRIGHT_BROWSERS_PATH=/ms-playwright

RUN npm install --global "@github/copilot@${COPILOT_VERSION}" "playwright@${PLAYWRIGHT_VERSION}" \
    && playwright install --with-deps chromium \
    && chmod -R a+rX /ms-playwright \
    && npm cache clean --force \
    && rm -rf /var/lib/apt/lists/*
