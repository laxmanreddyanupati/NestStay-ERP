export type DashboardData = {
  floorPlan: import("./floorTypes").FloorData;
  properties: number;
  rooms: number;
  beds: number;
  occupied: number;
  available: number;
  occupancy: number;
  activeResidents: number;
  monthlyCollections: number;
  pendingDues: number;
  todaysAdmissions: number;
  upcomingCheckouts: number;
  propertiesList: Array<{
    id: number;
    name: string;
    location: string;
    rooms: number;
    beds: number;
    occupied: number;
  }>;
};
const configuredApiUrl = import.meta.env.VITE_API_URL?.trim();
const base = configuredApiUrl
  ? `${/^[a-z][a-z\d+.-]*:\/\//i.test(configuredApiUrl) ? "" : "https://"}${configuredApiUrl}`.replace(/\/$/, "")
  : import.meta.env.PROD
    ? "https://neststay-erp-api.onrender.com"
    : "http://localhost:5050";
export async function login(email: string, password: string) {
  const r = await fetch(`${base}/api/auth/login`, {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ email, password }),
  });
  if (!r.ok) throw new Error(r.status === 401 ? "Check your email and password. If you changed your temporary password, use your new password." : `Login service returned HTTP ${r.status}.`);
  const data = await r.json();
  sessionStorage.setItem("neststay_token", data.accessToken);
  sessionStorage.setItem("neststay_refresh", data.refreshToken);
  return data;
}

let renewal: Promise<void> | undefined;
const getCache = new Map<string, { expires: number; value: unknown }>();
const getInFlight = new Map<string, Promise<unknown>>();
const GET_TTL = 15_000;
const cacheKey = (path: string) => `${sessionStorage.getItem("neststay_token") ?? "anonymous"}:${path}`;
export function invalidateApiCache(prefix?: string) {
  for (const key of getCache.keys()) if (!prefix || key.endsWith(`:${prefix}`) || key.includes(`:${prefix}?`)) getCache.delete(key);
}
async function rotate(){
  const refreshToken=sessionStorage.getItem("neststay_refresh");
  if(!refreshToken)return;
  const r=await fetch(base+"/api/auth/refresh",{
    method:"POST",headers:{"Content-Type":"application/json"},body:JSON.stringify({refreshToken})
  });
  if(r.status===401)return;
  if(!r.ok)throw Error("Session renewal failed");
  const data=await r.json();
  if(sessionStorage.getItem("neststay_refresh")===refreshToken){
    sessionStorage.setItem("neststay_token",data.accessToken);
    sessionStorage.setItem("neststay_refresh",data.refreshToken);
  }
}
export function clearSession(){
  sessionStorage.removeItem("neststay_token");
  sessionStorage.removeItem("neststay_refresh");
  localStorage.removeItem("neststay_token");
}
export async function changePassword(currentPassword:string,newPassword:string){
  await request("auth/change-password","POST",{currentPassword,newPassword});
}
export async function residentDocuments(residentId:number){
  return request<any[]>(`resident-documents/resident/${residentId}`);
}
export async function uploadResidentDocument(residentId:number,file:File,documentType:string,notes=""){
  const token=sessionStorage.getItem("neststay_token");
  const form=new FormData(); form.append("file",file); form.append("documentType",documentType); form.append("notes",notes);
  const r=await fetch(base+`/api/resident-documents/resident/${residentId}`,{method:"POST",headers:{Authorization:"Bearer "+token},body:form});
  if(!r.ok) throw Error(await r.text()||`Upload failed (${r.status})`);
  return r.json();
}
export async function downloadResidentDocument(id:number){
  const token=sessionStorage.getItem("neststay_token");
  const r=await fetch(base+`/api/resident-documents/${id}/download`,{headers:{Authorization:"Bearer "+token}});
  if(!r.ok) throw Error(`Document download failed (${r.status})`);
  const blob=await r.blob(); const url=URL.createObjectURL(blob); const a=document.createElement("a"); a.href=url; a.download="resident-document"; a.click(); URL.revokeObjectURL(url);
}
export async function request<T = unknown>(
  path: string,
  method = "GET",
  body?: unknown,
  retry=true,
): Promise<T> {
  const token=sessionStorage.getItem("neststay_token");
  if(path==="auth/logout")body={refreshToken:sessionStorage.getItem("neststay_refresh")};
  const isGet = method === "GET" && !body;
  const key = isGet ? cacheKey(path) : "";
  if (isGet) {
    const cached = getCache.get(key);
    if (cached && cached.expires > Date.now()) return cached.value as T;
    const pending = getInFlight.get(key);
    if (pending) return pending as Promise<T>;
  }
  const run = async (): Promise<T> => {
  const r = await fetch(base + "/api/" + path, {
    method,
    headers: {
      Authorization: "Bearer " + token,
      ...(body ? { "Content-Type": "application/json" } : {}),
    },
    body: JSON.stringify(body),
  });
  if (r.status === 401) {
    if(retry){
      if(token===sessionStorage.getItem("neststay_token"))
        await (renewal??=rotate().finally(()=>{renewal=undefined}));
      if(sessionStorage.getItem("neststay_token")&&token!==sessionStorage.getItem("neststay_token"))
        return request<T>(path,method,body,false);
    }
    clearSession();
    location.reload();
  }
  const raw = await r.text();
  let value;
  try {
    value = JSON.parse(raw);
  } catch {
    value = raw;
  }
  if (!r.ok)
    throw new Error(
      `${path} (HTTP ${r.status}): ` +
      (value?.errors
        ? Object.values(value.errors).flat().join(" ")
        : value?.message ||
            value?.title ||
            String(value || "Request failed " + r.status).slice(0, 250)),
    );
  if (isGet) getCache.set(key, { value, expires: Date.now() + GET_TTL });
  else invalidateApiCache();
  return value;
  };
  if (!isGet) return run();
  const pending = run().finally(() => getInFlight.delete(key));
  getInFlight.set(key, pending);
  return pending;
}

export async function uploadFile<T = unknown>(path: string, file: File, fields: Record<string, string> = {}, onProgress?: (percent: number) => void): Promise<T> {
  const form = new FormData(); form.append("file", file); Object.entries(fields).forEach(([key, value]) => form.append(key, value));
  const token = sessionStorage.getItem("neststay_token");
  return await new Promise<T>((resolve, reject) => {
    const xhr = new XMLHttpRequest(); xhr.open("POST", base + "/api/" + path); if (token) xhr.setRequestHeader("Authorization", "Bearer " + token);
    xhr.upload.onprogress = e => { if (e.lengthComputable) onProgress?.(Math.round(e.loaded / e.total * 100)); };
    xhr.onload = () => { if (xhr.status >= 200 && xhr.status < 300) resolve(xhr.responseText ? JSON.parse(xhr.responseText) : ({} as T)); else reject(new Error(xhr.responseText || `Upload failed (${xhr.status})`)); };
    xhr.onerror = () => reject(new Error("Upload failed. Check your connection.")); xhr.send(form);
  });
}
export async function downloadPrivate(path: string): Promise<Blob> {
  const token = sessionStorage.getItem("neststay_token"); const response = await fetch(base + "/api/" + path, { headers: { Authorization: "Bearer " + token } });
  if (!response.ok) throw new Error(response.status === 403 ? "You are not authorized to access this document." : "Document download failed.");
  return response.blob();
}
