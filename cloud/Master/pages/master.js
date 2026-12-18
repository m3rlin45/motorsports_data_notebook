// The master tool's page (#434 B9; slice 8, piece B1): a throwaway check, until the tool's own
// sign-in replaces it, that this browser and a security key make a credential whose relying-party ID
// is this page's host (the service's run.app address), with the user verified. It sends nothing
// and keeps nothing: the credential lives in this page's memory alone and the page makes no
// request. The key is asked not to keep a discoverable credential, which is a request and not a
// guarantee: a phone over hybrid or a password manager may keep one, registered nowhere.
"use strict";

// What the authenticator data's flags byte says (WebAuthn, section 6.1): user present, user
// verified, backup eligible, backed up.
function flagsOf(authenticatorData) {
  const flags = new Uint8Array(authenticatorData)[32];
  return {
    userPresent: (flags & 0x01) !== 0,
    userVerified: (flags & 0x04) !== 0,
    backupEligible: (flags & 0x08) !== 0,
    backedUp: (flags & 0x10) !== 0,
  };
}

function random(length) {
  return crypto.getRandomValues(new Uint8Array(length));
}

// The options of the check's credential: for this host, a hardware key, the user verified.
function creationOptions(host) {
  return {
    rp: { id: host, name: "Inferno Racing operator (check)" },
    user: { id: random(16), name: "check", displayName: "Security key check" },
    challenge: random(32),
    pubKeyCredParams: [
      { type: "public-key", alg: -7 },
      { type: "public-key", alg: -8 },
      { type: "public-key", alg: -257 },
    ],
    authenticatorSelection: {
      authenticatorAttachment: "cross-platform",
      residentKey: "discouraged",
      requireResidentKey: false,
      userVerification: "required",
    },
    hints: ["security-key"],
    attestation: "none",
    timeout: 120000,
  };
}

function describe(error) {
  return error && error.name ? error.name + ": " + error.message : String(error);
}

if (typeof document !== "undefined") {
  const host = window.location.hostname;
  const outcome = document.getElementById("outcome");
  const use = document.getElementById("use");
  let made = null;

  // Each ceremony is started in the click itself, with nothing awaited first: Safari asks for a
  // user's gesture.
  document.getElementById("make").addEventListener("click", () => {
    outcome.textContent = "Touch your security key.";
    made = null;
    use.disabled = true;
    navigator.credentials.create({ publicKey: creationOptions(host) }).then(
      (credential) => {
        made = credential.rawId;
        const flags = credential.response.getAuthenticatorData ? flagsOf(credential.response.getAuthenticatorData()) : null;
        const transports = credential.response.getTransports ? credential.response.getTransports().join(", ") : "not said";
        outcome.textContent = [
          "Made a credential for " + host + ".",
          "User verified: " + (flags ? (flags.userVerified ? "yes" : "NO") : "not said"),
          "Backup eligible (a synced passkey, not a hardware key): " + (flags ? (flags.backupEligible ? "YES" : "no") : "not said"),
          "Transports: " + transports,
          "Nothing was sent. Touch the key again to check that it signs for this address.",
        ].join("\n");
        use.disabled = false;
      },
      (error) => {
        outcome.textContent = "No credential was made for " + host + ".\n" + describe(error);
      },
    );
  });

  use.addEventListener("click", () => {
    if (made === null) {
      return;
    }
    outcome.textContent = "Touch your security key again.";
    navigator.credentials
      .get({
        publicKey: {
          rpId: host,
          challenge: random(32),
          allowCredentials: [{ type: "public-key", id: made }],
          userVerification: "required",
          timeout: 120000,
        },
      })
      .then(
        (assertion) => {
          const flags = flagsOf(assertion.response.authenticatorData);
          outcome.textContent = [
            "The key signed for " + host + ".",
            "User verified: " + (flags.userVerified ? "yes" : "NO"),
            "Nothing was sent. Reload the page and the page forgets the credential.",
          ].join("\n");
        },
        (error) => {
          outcome.textContent = "The key did not sign for " + host + ".\n" + describe(error);
        },
      );
  });
}
