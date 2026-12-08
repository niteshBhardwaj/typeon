const path = "/api/authorship/reports";

export function credentials(form) {
  const data = new FormData(form);
  const account = String(data.get("account") ?? "").trim();
  const key = String(data.get("key") ?? "").trim();
  if (!/^[a-z0-9_-]{1,64}$/.test(account) || !/^[A-Za-z0-9_-]{43,128}$/.test(key)) {
    throw new Error("Enter your TypeOn account ID and access key.");
  }
  return `Bearer ${account}.${key}`;
}

export async function requestReport(authorization, { id, method = "GET", body, signal } = {}) {
  const headers = { Authorization: authorization };
  if (body) headers["Content-Type"] = "application/json";
  const response = await fetch(id ? `${path}/${encodeURIComponent(id)}` : path,
    { method, credentials: "omit", cache: "no-store", headers, body: body ? JSON.stringify(body) : undefined, signal });
  if (response.status === 401) throw new Error("Check the account ID and access key.");
  if (response.status === 404) throw new Error("This report is unavailable. The link may have expired or been revoked, or your account may lack access.");
  if (response.status === 400) throw new Error("Check the recipient account and refresh the report preview.");
  if (response.status === 409) throw new Error("The share request changed or expired. Refresh the preview and try again.");
  if (!response.ok) throw new Error("The report service couldn’t complete the request.");
  return response.status === 204 ? null : response.json();
}
