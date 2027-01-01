package com.aviv.saveapp;

import org.junit.jupiter.api.Test;
import org.springframework.boot.test.context.SpringBootTest;

// The env vars Aspire sets at runtime. Security stays on (the real wiring); the JWKS is fetched
// lazily and the route is never called, so neither Keycloak nor the backend is needed.
@SpringBootTest(properties = {
        "app.security.issuer-uri=https://keycloak.test/realms/save-app",
        "COLLECTIONS_DB_URL=http://localhost:5056",
        "ANALYTICS_SERVICE_URL=http://localhost:5057",
        "SEARCH_SERVICE_URL=http://localhost:5058",
        "SUGGEST_SERVICE_URL=http://localhost:5059",
        "MEDIA_SERVICE_URL=http://localhost:5062",
        "MEDIA_STORE_URL=http://localhost:8333",
})
class SaveAppGatewayApplicationTests {

	@Test
	void contextLoads() {
	}

}
