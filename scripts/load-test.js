import http from "k6/http";
import { check } from "k6";
import { uuidv4 } from "https://jslib.k6.io/k6-utils/1.4.0/index.js";

// NFR-02 Performance Test: 100 payments/sec sustained for 60 seconds against mock billers.
// Run with MOCK_FAST_MODE=true in compose.yaml:
//   k6 run -e BASE_URL=http://localhost:8080 -e JWT_TOKEN=<token> -e SERVICE_ID=<guid> scripts/load-test.js
export const options = {
  scenarios: {
    sustained_100_rps: {
      executor: "constant-arrival-rate",
      rate: 100,
      timeUnit: "1s",
      duration: "60s",
      preAllocatedVUs: 50,
      maxVUs: 200,
    },
  },
  thresholds: {
    http_req_failed: ["rate<0.01"],
    http_req_duration: ["p(95)<500"],
  },
};

const BASE_URL = __ENV.BASE_URL || "http://localhost:8080";
const JWT_TOKEN = __ENV.JWT_TOKEN || "";
const SERVICE_ID = __ENV.SERVICE_ID || "";
const METER_NUMBER = __ENV.METER_NUMBER || "1234567890";

export default function () {
  const payload = JSON.stringify({
    serviceId: SERVICE_ID,
    inputValues: {
      meter_number: METER_NUMBER,
    },
  });

  const params = {
    headers: {
      "Content-Type": "application/json",
      Authorization: `Bearer ${JWT_TOKEN}`,
      "Idempotency-Key": `k6-${uuidv4()}`,
    },
  };

  const res = http.post(`${BASE_URL}/api/payments`, payload, params);

  check(res, {
    "status is 200 or 202": (r) => r.status === 200 || r.status === 202,
  });
}
