# The app as static files behind Nginx. Nginx also passes /api to the API, so both share one address.
FROM node:24-alpine AS build
WORKDIR /src
COPY package.json package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY tsconfig*.json vite.config.ts index.html ./
COPY public public
COPY src/app src/app
COPY src/features src/features
COPY src/lib src/lib
COPY src/styles src/styles
COPY src/ui src/ui
COPY src/main.tsx src/*.d.ts src/
ARG VITE_API_URL
ARG VITE_LANDING
RUN test -n "$VITE_API_URL" && npm run build

FROM nginx:1.31-alpine
RUN rm -rf /usr/share/nginx/html/*
COPY deploy/nginx.conf.template /etc/nginx/templates/default.conf.template
COPY deploy/headers.conf /etc/nginx/headers.conf
COPY --from=build /src/dist /usr/share/nginx/html
