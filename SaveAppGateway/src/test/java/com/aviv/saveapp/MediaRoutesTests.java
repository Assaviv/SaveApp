package com.aviv.saveapp;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertNull;
import static org.junit.jupiter.api.Assertions.assertTrue;
import static org.mockito.Mockito.when;

import com.sun.net.httpserver.HttpExchange;
import com.sun.net.httpserver.HttpServer;
import java.io.IOException;
import java.net.InetSocketAddress;
import java.net.URI;
import java.time.Instant;
import org.junit.jupiter.api.AfterAll;
import org.junit.jupiter.api.BeforeEach;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.params.ParameterizedTest;
import org.junit.jupiter.params.provider.ValueSource;
import org.springframework.beans.factory.annotation.Value;
import org.springframework.boot.test.context.SpringBootTest;
import org.springframework.core.io.buffer.DataBuffer;
import org.springframework.core.io.buffer.DefaultDataBufferFactory;
import org.springframework.http.HttpMethod;
import org.springframework.security.oauth2.jwt.Jwt;
import org.springframework.security.oauth2.jwt.ReactiveJwtDecoder;
import org.springframework.test.context.DynamicPropertyRegistry;
import org.springframework.test.context.DynamicPropertySource;
import org.springframework.test.context.bean.override.mockito.MockitoBean;
import org.springframework.test.web.reactive.server.WebTestClient;
import org.springframework.web.reactive.function.BodyInserters;
import reactor.core.publisher.Flux;
import reactor.core.publisher.Mono;

/** What the media routes let through and what reaches the services behind them (one stub server for both). */
@SpringBootTest(webEnvironment = SpringBootTest.WebEnvironment.RANDOM_PORT, properties = {
        "app.security.issuer-uri=https://keycloak.test/realms/save-app",
        "COLLECTIONS_DB_URL=http://localhost:5056",
        "ANALYTICS_SERVICE_URL=http://localhost:5057",
        "SEARCH_SERVICE_URL=http://localhost:5058",
        "SUGGEST_SERVICE_URL=http://localhost:5059",
})
class MediaRoutesTests {

    private static final String SIGNED = "/api/files/media/user%7C1/file?X-Amz-SignedHeaders=host&X-Amz-Signature=a%2Fb";

    private static final HttpServer backend = startBackend();
    private static volatile HttpExchange received;

    @MockitoBean
    private ReactiveJwtDecoder decoder;

    private WebTestClient client;

    private static HttpServer startBackend() {
        try {
            var server = HttpServer.create(new InetSocketAddress("localhost", 0), 0);
            server.createContext("/", exchange -> {
                exchange.getRequestBody().readAllBytes();
                received = exchange;
                exchange.sendResponseHeaders(200, -1);
                exchange.close();
            });
            server.start();
            return server;
        } catch (IOException e) {
            throw new IllegalStateException(e);
        }
    }

    private static String backendHost() {
        return "localhost:" + backend.getAddress().getPort();
    }

    @DynamicPropertySource
    static void backendUrls(DynamicPropertyRegistry registry) {
        registry.add("MEDIA_SERVICE_URL", () -> "http://" + backendHost());
        registry.add("MEDIA_STORE_URL", () -> "http://" + backendHost());
    }

    @BeforeEach
    void setUp(@Value("${local.server.port}") int port) {
        received = null;
        client = WebTestClient.bindToServer().baseUrl("http://localhost:" + port).build();
        when(decoder.decode("token")).thenReturn(Mono.just(
                Jwt.withTokenValue("token").header("alg", "none").subject("user-1").expiresAt(Instant.now().plusSeconds(60)).build()));
    }

    @AfterAll
    static void stopBackend() {
        backend.stop(0);
    }

    private WebTestClient.RequestBodySpec request(String method, String rawUri) {
        // A URI, not a template: the signed query must not be encoded again.
        return client.method(HttpMethod.valueOf(method)).uri(builder -> URI.create(builder.build() + rawUri));
    }

    @ParameterizedTest
    @ValueSource(strings = {"GET", "PUT"})
    void files_needNoToken_andKeepTheSignedHostPathAndQuery(String method) {
        var request = request(method, SIGNED);
        if (method.equals("PUT")) request.bodyValue("bytes");
        request.exchange().expectStatus().isOk();

        assertEquals("/media/user%7C1/file?X-Amz-SignedHeaders=host&X-Amz-Signature=a%2Fb", received.getRequestURI().toString());
        assertEquals(backendHost(), received.getRequestHeaders().getFirst("Host"));
    }

    @ParameterizedTest
    @ValueSource(strings = {"DELETE", "POST", "HEAD", "PATCH"})
    void files_needATokenForOtherMethods(String method) {
        request(method, SIGNED).exchange().expectStatus().isUnauthorized();

        assertNull(received);
    }

    @ParameterizedTest
    @ValueSource(strings = {"/api/files/healthz", "/api/files/", "/api/files/other/user/file"})
    void onlyTheBucketIsOpen_notTheStoresOtherPaths(String path) {
        request("GET", path).exchange().expectStatus().isUnauthorized();

        assertNull(received);
    }

    @Test
    void files_dropTheTokenTheProfileAndWhatAProxyAdds() {
        // Tailscale Funnel sends the public host and the X-Forwarded-* headers.
        request("GET", SIGNED)
                .header("Host", "public.example.ts.net")
                .header("X-Forwarded-Host", "public.example.ts.net")
                .header("X-Forwarded-Proto", "https")
                .header("X-Forwarded-For", "203.0.113.9")
                .header("X-Forwarded-Port", "443")
                .header("X-Forwarded-Prefix", "/other")
                .header("Forwarded", "host=public.example.ts.net")
                .header("Origin", "https://localhost")
                .header("X-Profile", "{\"id\":\"someone\"}")
                .header("Authorization", "Bearer token")
                .exchange().expectStatus().isOk();

        var headers = received.getRequestHeaders();
        assertEquals(backendHost(), headers.getFirst("Host"));
        for (var name : headers.keySet()) {
            assertFalse(name.toLowerCase().matches("x-forwarded-.*|forwarded|origin|x-profile|authorization"), name);
        }
    }

    @Test
    void files_overTheLimit_are413_andNeverReachTheStore() {
        request("PUT", SIGNED).bodyValue(new byte[22 * 1024 * 1024]).exchange().expectStatus().isEqualTo(413);

        assertNull(received);
    }

    @Test
    void files_withoutALength_are411_soTheLimitCannotBeSkipped() {
        Flux<DataBuffer> chunks = Flux.range(0, 3).map(i -> DefaultDataBufferFactory.sharedInstance.wrap(new byte[1024]));

        request("PUT", SIGNED).body(BodyInserters.fromDataBuffers(chunks)).exchange().expectStatus().isEqualTo(411);

        assertNull(received);
    }

    @Test
    void media_withoutAToken_is401() {
        request("POST", "/api/Media/uploads").exchange().expectStatus().isUnauthorized();

        assertNull(received);
    }

    @Test
    void media_withAToken_getsTheUser() {
        request("POST", "/api/Media/uploads").header("Authorization", "Bearer token").exchange().expectStatus().isOk();

        assertEquals("/api/Media/uploads", received.getRequestURI().toString());
        assertTrue(received.getRequestHeaders().getFirst("X-Profile").contains("\"id\":\"user-1\""));
    }
}
