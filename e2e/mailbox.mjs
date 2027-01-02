// Accepts mail the way the real provider's API does, keeps it in memory, and sends nothing.
import { createServer } from "node:http";
const messages = [];
createServer((request, response) => {
  if (request.method === "GET") { response.setHeader("Content-Type", "application/json"); return response.end(JSON.stringify(messages)); }
  let body = "";
  request.on("data", (part) => { body += part; });
  request.on("end", () => { messages.push(JSON.parse(body)); response.end("{}"); });
}).listen(Number(process.argv[2]), "127.0.0.1");
