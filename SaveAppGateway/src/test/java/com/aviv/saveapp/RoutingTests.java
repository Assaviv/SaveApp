package com.aviv.saveapp;

import static org.junit.jupiter.api.Assertions.assertEquals;

import org.junit.jupiter.params.ParameterizedTest;
import org.junit.jupiter.params.provider.CsvSource;
import org.springframework.beans.factory.annotation.Autowired;
import org.springframework.boot.test.context.SpringBootTest;
import org.springframework.cloud.gateway.route.Route;
import org.springframework.cloud.gateway.route.RouteLocator;
import org.springframework.mock.http.server.reactive.MockServerHttpRequest;
import org.springframework.mock.web.server.MockServerWebExchange;

/** Which backend each path goes to. No request is sent. */
@SpringBootTest(properties = {
        "app.security.issuer-uri=https://keycloak.test/realms/save-app",
        "COLLECTIONS_DB_URL=http://localhost:5056",
        "ANALYTICS_SERVICE_URL=http://localhost:5057",
        "SEARCH_SERVICE_URL=http://localhost:5058",
        "SUGGEST_SERVICE_URL=http://localhost:5059",
        "MEDIA_SERVICE_URL=http://localhost:5062",
        "MEDIA_STORE_URL=http://localhost:8333",
})
class RoutingTests {

    @Autowired
    private RouteLocator routes;

    @ParameterizedTest
    @CsvSource({
            "/api/RAG/search, http://localhost:5058",
            "/api/Analytics/overview, http://localhost:5057",
            "/api/Collections/1/Cards, http://localhost:5056",
            "/api/Suggest, http://localhost:5059",
            "/api/Media/uploads, http://localhost:5062",
            "/api/files/media/user/file, http://localhost:8333",
    })
    void eachPathGoesToItsService(String path, String uri) {
        var exchange = MockServerWebExchange.from(MockServerHttpRequest.get(path));

        Route route = routes.getRoutes().filterWhen(r -> r.getPredicate().apply(exchange)).blockFirst();

        assertEquals(uri, route.getUri().toString());
    }
}
