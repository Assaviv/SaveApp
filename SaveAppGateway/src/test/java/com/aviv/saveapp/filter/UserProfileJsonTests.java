package com.aviv.saveapp.filter;

import static org.assertj.core.api.Assertions.assertThat;

import com.aviv.saveapp.contracts.UserProfile;
import org.junit.jupiter.api.Test;
import tools.jackson.databind.json.JsonMapper;

/** The X-Profile header is read by CollectionsService: its JSON must stay {"id":…,"name":…}. */
class UserProfileJsonTests {

    @Test
    void serializesIdAndName() {
        String json = JsonMapper.builder().build().writeValueAsString(new UserProfile("sub-1").name("Dana"));

        assertThat(json).isEqualTo("{\"id\":\"sub-1\",\"name\":\"Dana\"}");
    }
}
