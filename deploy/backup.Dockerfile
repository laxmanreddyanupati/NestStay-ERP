FROM postgres:17-alpine
RUN apk add --no-cache openssl
COPY backup.sh restore.sh /scripts/
RUN chmod +x /scripts/*.sh
ENTRYPOINT ["/scripts/backup.sh"]
CMD ["nightly"]
