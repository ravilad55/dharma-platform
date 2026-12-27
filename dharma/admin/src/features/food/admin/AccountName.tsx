import Box from "@mui/material/Box";

import { useAccountNames } from "../hooks";

/** Name and masked phone of an account, or its id where the API offers no name. */
export function AccountName({ userId }: { userId: string }) {
  const user = useAccountNames().data?.get(userId);
  if (user) {
    return (
      <>
        {user.displayName ?? "Unnamed user"}
        <Box component="span" sx={{ display: "block", color: "text.secondary", fontSize: 14 }}>
          {user.maskedPhone}
        </Box>
      </>
    );
  }
  return <Box component="span">Account {userId}</Box>;
}
