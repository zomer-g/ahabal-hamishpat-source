import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { useState } from "react";
import { MemoryRouter } from "react-router-dom";
import { describe, expect, it } from "vitest";

import type { AppSettings } from "../lib/api";
import { isValidIsraeliId } from "../lib/israeliId";
import { IdNumberField, LocalDataSection } from "./SettingsPage";

describe("the ID number a certificate does not carry", () => {
  // 4.11: the wizard said "enter it in settings", and settings had nowhere to enter it. The
  // first PIN prompt was skipped for want of it, and nothing synced.
  function Field() {
    const [value, setValue] = useState("");
    return <IdNumberField value={value} onChange={setValue} />;
  }

  it("asks for it, and says nothing syncs without it", () => {
    render(<Field />);

    expect(screen.getByLabelText("מספר זהות של עורך הדין")).toBeInTheDocument();
    expect(screen.getByText(/בלי מספר הזהות התיקים אינם מסתנכרנים/)).toBeInTheDocument();
  });

  it("says when the check digit is wrong, and keeps only digits", async () => {
    render(<Field />);
    const input = screen.getByLabelText("מספר זהות של עורך הדין");

    await userEvent.type(input, "12-345-6789");
    expect(input).toHaveValue("123456789");
    expect(screen.getByText(/המספר אינו תקין/)).toBeInTheDocument();

    await userEvent.clear(input);
    await userEvent.type(input, "123456782");
    expect(screen.queryByText(/המספר אינו תקין/)).not.toBeInTheDocument();
  });

  it("checks the number as the server does", () => {
    expect(isValidIsraeliId("123456782")).toBe(true);
    expect(isValidIsraeliId("000000018")).toBe(true);
    expect(isValidIsraeliId("123456789")).toBe(false);
    expect(isValidIsraeliId("000000000")).toBe(false);
    expect(isValidIsraeliId("18")).toBe(false);
  });
});

// Only what the section reads. The rest of the object is the screen's business.
const settings = (fetchDocumentsInBackground: boolean) =>
  ({ fetchDocumentsInBackground }) as AppSettings;

describe("the documents-on-this-computer section", () => {
  // It once held "שמרו עותקים מקומיים של מסמכים", off, and nothing read it: documents were
  // saved whatever it said. A switch here would be a promise again.
  it("offers no switch of its own", () => {
    render(<LocalDataSection settings={settings(true)} />, { wrapper: MemoryRouter });

    expect(screen.queryByRole("checkbox")).not.toBeInTheDocument();
    expect(screen.queryByText(/שמרו עותקים מקומיים/)).not.toBeInTheDocument();
  });

  it("says every document in a tracked case is kept while the background fetch is on", () => {
    render(<LocalDataSection settings={settings(true)} />, { wrapper: MemoryRouter });

    expect(screen.getByText(/כל מסמך בתיקים שבמעקב נשמר במחשב/)).toBeInTheDocument();
    expect(screen.getByText(/התוכנה אינה מוחקת מסמכים מעצמה/)).toBeInTheDocument();
  });

  it("says what is still kept, and that nothing saved goes away, while it is off", () => {
    render(<LocalDataSection settings={settings(false)} />, { wrapper: MemoryRouter });

    expect(screen.getByText(/ההשלמה ברקע כבויה/)).toBeInTheDocument();
    expect(screen.getByText(/וכל מסמך שפותחים/)).toBeInTheDocument();
    expect(screen.getByText(/מה שכבר נשמר נשאר/)).toBeInTheDocument();
  });
});
