// Values from e2e/run.sh. Passwords come from the secrets file through the environment and are never printed.
function need(name: string) {
  const v = process.env[name];
  if (!v) throw new Error(`${name} is not set. Run the tests with: bash portal/web/e2e/run.sh`);
  return v;
}

export const env = {
  get portal() {
    return need("PORTAL_URL");
  },
  get screenshots() {
    return process.env.PDM_E2E_SCREEN_DIR || "../../docs/screenshots/g6";
  },
  get gitea() {
    return need("GITEA_URL");
  },
  get testRepo() {
    return need("PDM_E2E_REPO");
  },
  get season() {
    return need("PDM_E2E_SEASON");
  },
  get team() {
    return need("PDM_E2E_TEAM");
  },
  student: {
    get login() {
      return need("PDM_E2E_STUDENT");
    },
    get password() {
      return need("PDM_E2E_STUDENT_PASSWORD");
    },
  },
  admin: {
    get login() {
      return need("PDM_E2E_ADMIN");
    },
    get password() {
      return need("PDM_E2E_ADMIN_PASSWORD");
    },
    get token() {
      return need("PDM_E2E_ADMIN_TOKEN");
    },
  },
};

export const STATE = { student: "e2e/.auth/student.json", admin: "e2e/.auth/admin.json" };

// Part numbers in the seed (e2e/seed.sh).
export const num = (seq: string) => `${env.team}-${env.season.slice(-2)}-IN-${seq}`;
