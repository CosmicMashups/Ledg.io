// Stand-in for Supabase Storage in the restore drill: server-side upload and download only, files in memory-backed disk.
const http = require('http');
const fs = require('fs');
const path = require('path');

http.createServer((request, response) => {
  const match = request.url.match(/^\/storage\/v1\/object\/[^/]+\/([0-9a-f-]+)\/([0-9a-f-]+)$/);
  if (!match || request.headers.apikey !== 'drill-key') { response.writeHead(403).end(); return; }
  const file = path.join('/tmp/objects', match[1], match[2]);
  if (request.method === 'POST') {
    fs.mkdirSync(path.dirname(file), { recursive: true });
    request.pipe(fs.createWriteStream(file)).on('finish', () => response.writeHead(200).end('{}'));
  } else if (request.method === 'GET' && fs.existsSync(file)) {
    fs.createReadStream(file).pipe(response);
  } else response.writeHead(404).end('{"error":"not_found"}');
}).listen(8000);
